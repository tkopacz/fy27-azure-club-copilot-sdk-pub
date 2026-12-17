use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::time::Duration;

use anyhow::{Context, bail};
use clap::Parser;
use guardian::guardian::Mode;
use guardian::journal::Journal;
use guardian::session::{Config, Environment, Outcome, save_cases};
use tracing_subscriber::EnvFilter;

/// Strażnik danych osobowych: triage reklamacji z tokenizacją danych osobowych przed modelem.
#[derive(Parser, Debug)]
#[command(version, about)]
struct Args {
    /// Katalog z plikami R-xxxx.txt albo pojedynczy plik reklamacji.
    #[arg(long = "wejscie", value_name = "WEJSCIE")]
    input: PathBuf,

    /// Tryb strażnika na drucie: `maskuj` podmienia dane na tokeny, `blokuj` odrzuca żądanie.
    #[arg(
        long = "tryb",
        value_name = "TRYB",
        value_enum,
        default_value = "maskuj"
    )]
    mode: Mode,

    /// Wyłącza tokenizację wyniku narzędzia (symuluje narzędzie, które o niej zapomniało).
    #[arg(long = "wylacz-tokenizacje-wyniku")]
    disable_result_tokenization: bool,

    /// Wyłącza hook po narzędziu (drugie zabezpieczenie).
    #[arg(long = "wylacz-hook")]
    disable_hook: bool,

    /// Wyłącza tokenizację treści reklamacji przed wysłaniem do modelu.
    #[arg(long = "wylacz-tokenizacje-wejscia")]
    disable_input_tokenization: bool,

    /// Model z katalogu Copilot.
    #[arg(long, default_value = "auto")]
    model: String,

    /// Dozwolone modele, po przecinku: sprawdza je strażnik na drucie i runtime (`policy.allowedModels`).
    #[arg(
        long = "dozwolone-modele",
        value_name = "DOZWOLONE_MODELE",
        value_delimiter = ','
    )]
    allowed_models: Vec<String>,

    /// Nie przekazuje listy dozwolonych modeli do runtime'u; model odrzuca wtedy tylko strażnik na drucie.
    #[arg(long = "wylacz-polityke-runtime")]
    disable_runtime_policy: bool,

    /// Przetwarza tylko wskazane reklamacje (np. R-0007,R-0012).
    #[arg(long = "tylko", value_name = "TYLKO", value_delimiter = ',')]
    only: Vec<String>,

    /// Katalog wyników (`R-xxxx.odpowiedz.md`, `sprawy.jsonl`).
    #[arg(long = "wyjscie", value_name = "WYJSCIE", default_value = "out")]
    output: PathBuf,

    /// CRM testowy; domyślnie `crm.json` obok reklamacji.
    #[arg(long)]
    crm: Option<PathBuf>,

    /// Katalog danych runtime'u (tryb empty); domyślnie tymczasowy, usuwany po zakończeniu.
    #[arg(long = "katalog-danych", value_name = "KATALOG_DANYCH")]
    data_dir: Option<PathBuf>,

    /// Limit czasu jednej reklamacji w sekundach.
    #[arg(
        long = "limit-czasu",
        value_name = "LIMIT_CZASU",
        default_value_t = 180
    )]
    timeout: u64,
}

fn load_complaints(input: &Path, only: &[String]) -> anyhow::Result<Vec<(String, String)>> {
    let mut paths = Vec::new();
    if input.is_dir() {
        for entry in std::fs::read_dir(input).with_context(|| input.display().to_string())? {
            let path = entry?.path();
            let name = path
                .file_name()
                .and_then(|n| n.to_str())
                .unwrap_or_default();
            if name.starts_with("R-") && name.ends_with(".txt") {
                paths.push(path);
            }
        }
        paths.sort();
    } else {
        paths.push(input.to_path_buf());
    }

    let mut complaints = Vec::new();
    for path in paths {
        let id = path
            .file_stem()
            .and_then(|n| n.to_str())
            .unwrap_or_default()
            .to_owned();
        if !only.is_empty() && !only.contains(&id) {
            continue;
        }
        let content = std::fs::read_to_string(&path)
            .with_context(|| path.display().to_string())?
            .replace("\r\n", "\n");
        complaints.push((id, content));
    }
    if complaints.is_empty() {
        bail!("nie znaleziono reklamacji w {}", input.display());
    }
    Ok(complaints)
}

fn summarize(outcome: &Outcome) -> String {
    let cases = outcome
        .cases
        .iter()
        .map(|c| format!("{} ({}, {})", c.number, c.category, c.priority))
        .collect::<Vec<_>>()
        .join(", ");
    let status = match &outcome.error {
        Some(error) => format!("BŁĄD: {error}"),
        None => format!("sprawa {}", if cases.is_empty() { "—" } else { &cases }),
    };
    format!(
        "{}: {status} | żądań {} ({} B), zamaskowano {}, zablokowano {}, tokenów {}",
        outcome.id,
        outcome.counters.requests,
        outcome.counters.bytes,
        outcome.counters.masked,
        outcome.counters.blocked,
        outcome.token_count,
    )
}

fn yes_no(value: bool) -> &'static str {
    if value { "tak" } else { "nie" }
}

async fn run(args: Args) -> anyhow::Result<()> {
    let complaints = load_complaints(&args.input, &args.only)?;
    let crm = match &args.crm {
        Some(path) => path.clone(),
        None if args.input.is_dir() => args.input.join("crm.json"),
        None => args
            .input
            .parent()
            .unwrap_or(Path::new("."))
            .join("crm.json"),
    };
    let (data_dir, remove) = match args.data_dir {
        Some(dir) => (
            std::path::absolute(&dir).with_context(|| format!("ścieżka {}", dir.display()))?,
            false,
        ),
        None => (
            std::env::temp_dir().join(format!("straznik-copilot-{}", std::process::id())),
            true,
        ),
    };

    let mut config = Config::new(crm, data_dir);
    config.mode = args.mode;
    config.input_tokenization = !args.disable_input_tokenization;
    config.result_tokenization = !args.disable_result_tokenization;
    config.hook = !args.disable_hook;
    config.model = args.model;
    config.model_policy = if args.disable_runtime_policy {
        Vec::new()
    } else {
        args.allowed_models.clone()
    };
    config.allowed_models = args.allowed_models;
    config.remove_data_dir = remove;
    config.timeout = Duration::from_secs(args.timeout);

    println!(
        "Strażnik danych osobowych: tryb {}, tokenizacja wejścia: {}, wyniku: {}, hook: {}, reklamacji: {}",
        config.mode,
        yes_no(config.input_tokenization),
        yes_no(config.result_tokenization),
        yes_no(config.hook),
        complaints.len(),
    );

    let journal = Arc::new(Journal::new());
    let environment = Environment::start(config, Arc::clone(&journal)).await?;

    let mut outcomes = Vec::new();
    for (id, content) in &complaints {
        let outcome = tokio::select! {
            outcome = environment.process(id, content) => outcome?,
            _ = tokio::signal::ctrl_c() => {
                println!("Przerwano.");
                break;
            }
        };
        outcome.save(&args.output)?;
        println!("{}", summarize(&outcome));
        outcomes.push(outcome);
    }
    save_cases(&args.output, &outcomes)?;

    let (requests, masked, blocked, with_error) = outcomes.iter().fold((0, 0, 0, 0), |acc, o| {
        (
            acc.0 + o.counters.requests,
            acc.1 + o.counters.masked,
            acc.2 + o.counters.blocked,
            acc.3 + usize::from(o.error.is_some()),
        )
    });
    println!(
        "Razem: {} reklamacji, {requests} żądań do modelu, zamaskowano {masked}, zablokowano {blocked}, z błędem: {with_error}. Wyniki: {}",
        outcomes.len(),
        args.output.display(),
    );
    environment.stop().await
}

#[tokio::main]
async fn main() -> anyhow::Result<()> {
    tracing_subscriber::fmt()
        .with_env_filter(
            EnvFilter::try_from_default_env().unwrap_or_else(|_| EnvFilter::new("warn")),
        )
        .with_writer(std::io::stderr)
        .with_target(false)
        .init();
    run(Args::parse()).await
}
