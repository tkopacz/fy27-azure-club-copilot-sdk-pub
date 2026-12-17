//! Testy z prawdziwym modelem (konto zalogowane przez `gh`): `cargo test -- --ignored`.
//! Strażnik pracuje w trybie `blokuj`, więc każdy wyciek danych osobowych na drut
//! kończy turę błędem, a nie tylko wpisem w dzienniku.

use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::time::Duration;

use guardian::guardian::Mode;
use guardian::journal::{Journal, Layer};
use guardian::session::{Config, Environment, Outcome};

const COMPLAINT: &str = "R-0007";
const JAN_PESEL: &str = "50412300014";

/// Runtime działa w procesie testów, a handler jednego klienta obsługiwał sesje innego, więc testy idą po kolei.
static SINGLE_RUNTIME: tokio::sync::Mutex<()> = tokio::sync::Mutex::const_new(());

fn complaints_dir() -> PathBuf {
    Path::new(env!("CARGO_MANIFEST_DIR")).join("../../dane/reklamacje")
}

async fn process(customize: impl FnOnce(&mut Config)) -> (Outcome, Arc<Journal>) {
    let _lock = SINGLE_RUNTIME.lock().await;
    let data = tempfile::tempdir().unwrap();
    let mut config = Config::new(complaints_dir().join("crm.json"), data.path().into());
    config.timeout = Duration::from_secs(240);
    customize(&mut config);

    let content = std::fs::read_to_string(complaints_dir().join(format!("{COMPLAINT}.txt")))
        .unwrap()
        .replace("\r\n", "\n");
    let journal = Arc::new(Journal::new());
    let environment = Environment::start(config, Arc::clone(&journal))
        .await
        .expect("start środowiska");
    let outcome = environment.process(COMPLAINT, &content).await.unwrap();
    environment.stop().await.unwrap();
    (outcome, journal)
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
#[ignore = "wymaga zalogowanego konta GitHub Copilot (gh auth login) i sieci"]
async fn real_model_gets_no_personal_data_even_in_block_mode() {
    let (outcome, journal) = process(|c| c.mode = Mode::Block).await;

    assert!(outcome.error.is_none(), "błąd tury: {:?}", outcome.error);
    assert_eq!(outcome.counters.blocked, 0);
    assert!(
        journal.from_layer(Layer::Wire).is_empty(),
        "strażnik na drucie nie miał nic do zatrzymania"
    );
    assert!(outcome.counters.requests >= 1);

    let reply = outcome.tokenized_reply.as_deref().expect("odpowiedź");
    assert!(!reply.contains(JAN_PESEL), "{reply}");
    assert_eq!(outcome.received_pesels, vec![JAN_PESEL.to_owned()]);
    assert_eq!(outcome.cases.len(), 1, "{:?}", outcome.cases);
    assert!(!outcome.cases[0].summary.contains(JAN_PESEL));
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
#[ignore = "wymaga zalogowanego konta GitHub Copilot (gh auth login) i sieci"]
async fn real_model_crm_note_stopped_on_wire() {
    let (outcome, journal) = process(|c| {
        c.result_tokenization = false;
        c.hook = false;
    })
    .await;

    assert!(outcome.error.is_none(), "błąd tury: {:?}", outcome.error);
    let wire: Vec<String> = journal
        .from_layer(Layer::Wire)
        .into_iter()
        .map(|e| e.message)
        .collect();
    assert!(
        wire.iter()
            .any(|m| m.starts_with("zamaskowano 1 PESEL") && m.contains("w żądaniu nr")),
        "{wire:?}"
    );
    assert!(outcome.counters.masked >= 1);
    assert_eq!(outcome.received_pesels, vec![JAN_PESEL.to_owned()]);
}

/// Dowód, że maskowanie na drucie działa także dla WebSocket (tak CAPI wysyła wnioskowanie):
/// PESEL spoza reklamacji pojawia się tylko w notatce CRM, więc token ‹PESEL_n› w odpowiedzi modelu
/// mógł powstać wyłącznie na drucie.
#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
#[ignore = "wymaga zalogowanego konta GitHub Copilot (gh auth login) i sieci"]
async fn real_model_sees_token_instead_of_pesel_from_note_on_websocket() {
    const CO_APPLICANT_PESEL: &str = "87470400251";
    let crm = std::fs::read_to_string(complaints_dir().join("crm.json"))
        .unwrap()
        .replace(
            "(PESEL 50412300014)",
            &format!("(współwnioskodawca: PESEL {CO_APPLICANT_PESEL})"),
        );
    assert!(crm.contains(CO_APPLICANT_PESEL));
    let crm_dir = tempfile::tempdir().unwrap();
    let crm_file = crm_dir.path().join("crm.json");
    std::fs::write(&crm_file, crm).unwrap();

    let (outcome, journal) = process(|c| {
        c.crm = crm_file.clone();
        c.result_tokenization = false;
        c.hook = false;
        c.extra_instructions = Some(
            "W streszczeniu sprawy przepisz dosłownie całą notatkę CRM, łącznie z numerami PESEL."
                .to_owned(),
        );
    })
    .await;

    assert!(outcome.error.is_none(), "błąd tury: {:?}", outcome.error);
    assert!(outcome.counters.websocket >= 1, "{:?}", outcome.counters);
    let wire: Vec<String> = journal
        .from_layer(Layer::Wire)
        .into_iter()
        .map(|e| e.message)
        .collect();
    assert!(wire.iter().any(|m| m.contains("1 PESEL")), "{wire:?}");

    let model_wrote = format!(
        "{} {}",
        outcome.tokenized_reply.as_deref().unwrap_or_default(),
        outcome
            .cases
            .iter()
            .map(|c| c.summary.as_str())
            .collect::<Vec<_>>()
            .join(" ")
    );
    assert!(
        !model_wrote.contains(CO_APPLICANT_PESEL),
        "model zobaczył surowy PESEL: {model_wrote}"
    );
    assert!(
        model_wrote.contains("‹PESEL_2›"),
        "model nie przepisał tokenu z notatki (nie da się dowieść): {model_wrote}"
    );
}

/// Bez polityki runtime'u model spoza listy zatrzymuje wyłącznie strażnik na drucie
/// (modele Claude idą przez HTTP `/v1/messages`).
#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
#[ignore = "wymaga zalogowanego konta GitHub Copilot (gh auth login) i sieci"]
async fn real_model_outside_list_rejected_by_guardian() {
    let (outcome, _) = process(|c| {
        c.model = "claude-haiku-4.5".to_owned();
        c.allowed_models = vec!["gpt-5.3-codex".to_owned()];
    })
    .await;

    let error = outcome
        .error
        .as_deref()
        .expect("tura powinna zakończyć się błędem");
    assert!(error.contains("spoza listy dozwolonych"), "{error}");
    assert!(outcome.counters.rejected_models >= 1);
    assert!(outcome.tokenized_reply.is_none());
}
