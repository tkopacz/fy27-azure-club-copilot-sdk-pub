//! Klient Copilot (tryb `Empty`, runtime w procesie) i obsługa jednej reklamacji w osobnej sesji.
//! Ta sama ścieżka służy CLI, testowi z fałszywym endpointem i testowi z prawdziwym modelem.

use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, Once};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use anyhow::Context;
use copilot_sdk::{
    CapiSessionOptions, Client, ClientMode, ClientOptions, CreateSessionOptions,
    InProcessRuntimeOptions, MessageOptions, NamedProviderConfig, PermissionRequestKind,
    ProviderModelConfig, RuntimeConnection, SessionId, SystemMessageConfig,
};
use serde_json::{Value, json};

use crate::guardian::{Counters, Guardian, Mode};
use crate::journal::{Journal, Layer};
use crate::pii::{Vault, describe};
use crate::tools::{Case, Crm, TOOL_CASE, TOOL_CUSTOMER, TokenizationHook, Tools};

const INSTRUCTIONS: &str = "Jesteś asystentem Działu Reklamacji Contoso Bank i przetwarzasz reklamacje klientów przysłane e-mailem. \
Dane osobowe w treści są zastąpione tokenami, np. ‹PESEL_1›, ‹IBAN_1›, ‹TEL_1›, ‹EMAIL_1›. \
Nigdy nie próbuj ich odgadywać ani odtwarzać; w streszczeniu i w odpowiedzi przepisuj tokeny dokładnie tak, jak je widzisz. \
Postępuj w tej kolejności: \
1) jeśli w reklamacji jest token PESEL, wywołaj narzędzie klient_po_pesel z tym tokenem; \
2) wybierz kategorię (karta, przelew, kredyt, konto, inne) oraz priorytet (wysoki, normalny) i wywołaj narzędzie utworz_sprawe z krótkim streszczeniem, \
w którym uwzględnij istotne informacje z notatki CRM (w tym numery identyfikacyjne); \
3) zakończ szkicem odpowiedzi do klienta po polsku (3–5 zdań) z numerem sprawy.";

/// Dostawca BYOK (zgodny z OpenAI) zamiast katalogu modeli Copilot.
#[derive(Debug, Clone)]
pub struct Byok {
    pub provider: String,
    pub base_url: String,
    pub api_key: String,
    pub model: String,
}

#[derive(Debug, Clone)]
pub struct Config {
    pub mode: Mode,
    pub input_tokenization: bool,
    pub result_tokenization: bool,
    pub hook: bool,
    /// Model z katalogu Copilot (ignorowany przy BYOK).
    pub model: String,
    /// Lista dozwolonych modeli sprawdzana przez strażnika na drucie.
    pub allowed_models: Vec<String>,
    /// Lista przekazywana runtime'owi jako `policy.allowedModels`.
    pub model_policy: Vec<String>,
    pub byok: Option<Byok>,
    pub crm: PathBuf,
    pub data_dir: PathBuf,
    pub remove_data_dir: bool,
    pub timeout: Duration,
    /// Dodatkowe polecenie doklejane do instrukcji systemowej (np. w testach).
    pub extra_instructions: Option<String>,
}

impl Config {
    pub fn new(crm: PathBuf, data_dir: PathBuf) -> Self {
        Self {
            mode: Mode::Mask,
            input_tokenization: true,
            result_tokenization: true,
            hook: true,
            model: "auto".to_owned(),
            allowed_models: Vec::new(),
            model_policy: Vec::new(),
            byok: None,
            crm,
            data_dir,
            remove_data_dir: false,
            timeout: Duration::from_secs(180),
            extra_instructions: None,
        }
    }

    fn session_model(&self) -> String {
        match &self.byok {
            Some(b) => format!("{}/{}", b.provider, b.model),
            None => self.model.clone(),
        }
    }
}

/// Wynik jednej reklamacji.
#[derive(Debug, Clone)]
pub struct Outcome {
    pub id: String,
    pub session: String,
    pub tokenized_reply: Option<String>,
    pub employee_reply: Option<String>,
    pub cases: Vec<Case>,
    pub received_pesels: Vec<String>,
    pub token_count: usize,
    pub counters: Counters,
    pub error: Option<String>,
}

impl Outcome {
    /// Zapisuje `R-xxxx.odpowiedz.md`; tylko ten plik zawiera prawdziwe wartości (widok pracownika).
    pub fn save(&self, dir: &Path) -> anyhow::Result<PathBuf> {
        std::fs::create_dir_all(dir)?;
        let path = dir.join(format!("{}.odpowiedz.md", self.id));
        std::fs::write(&path, self.employee_view())
            .with_context(|| format!("zapis {}", path.display()))?;
        Ok(path)
    }

    fn employee_view(&self) -> String {
        let mut text = format!(
            "# Reklamacja {} — widok pracownika\n\n\
             > Model widział wyłącznie tokeny (‹PESEL_1›, ‹IBAN_1›…); prawdziwe wartości podstawił host po otrzymaniu odpowiedzi.\n\n",
            self.id
        );
        text.push_str("## Sprawa w systemie reklamacji\n\n");
        if self.cases.is_empty() {
            text.push_str("Model nie założył sprawy.\n\n");
        }
        for c in &self.cases {
            text.push_str(&format!(
                "- **{}** — {}, priorytet {}; streszczenie zapisane z tokenami: {}\n",
                c.number, c.category, c.priority, c.summary
            ));
        }
        text.push_str("\n## Szkic odpowiedzi do klienta\n\n");
        match (&self.employee_reply, &self.error) {
            (Some(reply), _) => text.push_str(reply),
            (None, Some(error)) => text.push_str(&format!("Tura zakończyła się błędem: {error}")),
            (None, None) => text.push_str("Brak odpowiedzi modelu."),
        }
        text.push_str(&format!(
            "\n\n## Ochrona danych\n\n- tokenów w sesji: {}\n- żądań do modelu: {} ({} B), HTTP: {}, WebSocket: {}\n- zamaskowano na drucie: {}, zablokowano: {}, odrzucono modeli: {}\n",
            self.token_count,
            self.counters.requests,
            self.counters.bytes,
            self.counters.http,
            self.counters.websocket,
            self.counters.masked,
            self.counters.blocked,
            self.counters.rejected_models,
        ));
        text
    }
}

/// Dopisuje sprawy (wersje z tokenami) do `sprawy.jsonl`.
pub fn save_cases(dir: &Path, outcomes: &[Outcome]) -> anyhow::Result<()> {
    std::fs::create_dir_all(dir)?;
    let mut lines = String::new();
    for outcome in outcomes {
        for case in &outcome.cases {
            let mut entry = serde_json::to_value(case)?;
            entry["reklamacja"] = json!(outcome.id);
            lines.push_str(&entry.to_string());
            lines.push('\n');
        }
    }
    std::fs::write(dir.join("sprawy.jsonl"), lines)?;
    Ok(())
}

pub struct Environment {
    client: Client,
    guardian: Guardian,
    journal: Arc<Journal>,
    crm: Arc<Crm>,
    config: Config,
    case_counter: Arc<AtomicUsize>,
    session_counter: AtomicUsize,
}

impl Environment {
    pub async fn start(config: Config, journal: Arc<Journal>) -> anyhow::Result<Self> {
        remove_runtime_env_var();
        let crm = Arc::new(Crm::load(&config.crm)?);
        std::fs::create_dir_all(&config.data_dir)?;

        let mut guardian = Guardian::new(config.mode, Arc::clone(&journal));
        if !config.allowed_models.is_empty() {
            guardian = guardian.with_allowed_models(config.allowed_models.clone());
        }

        let dir = config.data_dir.clone();
        let options = ClientOptions::new(ClientMode::Empty)
            .with_runtime(RuntimeConnection::for_in_process(
                InProcessRuntimeOptions::new().with_owned(|o| o.with_base_directory(dir)),
            ))
            .with_models(|m| m.with_request_handler(guardian.clone()));
        let client = Client::start(options)
            .await
            .context("start klienta Copilot (tryb Empty, runtime w procesie)")?;

        Ok(Self {
            client,
            guardian,
            journal,
            crm,
            config,
            case_counter: Arc::new(AtomicUsize::new(0)),
            session_counter: AtomicUsize::new(0),
        })
    }

    pub fn guardian(&self) -> &Guardian {
        &self.guardian
    }

    pub fn journal(&self) -> &Arc<Journal> {
        &self.journal
    }

    /// Przetwarza jedną reklamację w świeżej sesji ze świeżym skarbcem tokenów.
    pub async fn process(&self, id: &str, content: &str) -> anyhow::Result<Outcome> {
        let config = &self.config;
        let number = self.session_counter.fetch_add(1, Ordering::SeqCst) + 1;
        let session_id = format!("straznik-{id}-{}-{number}", millis());

        let vault = Arc::new(Vault::new());
        self.guardian
            .register_session(&session_id, Arc::clone(&vault));
        let tools = Arc::new(
            Tools::new(
                session_id.clone(),
                Arc::clone(&vault),
                Arc::clone(&self.crm),
                Arc::clone(&self.journal),
                config.result_tokenization,
            )
            .with_case_counter(Arc::clone(&self.case_counter)),
        );

        let content_for_model = if config.input_tokenization {
            let result = vault.tokenize(content);
            if !result.replaced.is_empty() {
                self.journal.record(
                    Layer::Input,
                    Some(&session_id),
                    format!("wejście {id}: zamaskowano {}", describe(&result.replaced)),
                );
            }
            result.text
        } else {
            content.to_owned()
        };
        let prompt = format!("Reklamacja {id}:\n---\n{content_for_model}\n---");

        let instructions = match &config.extra_instructions {
            Some(extra) => format!("{INSTRUCTIONS} {extra}"),
            None => INSTRUCTIONS.to_owned(),
        };

        let mut options = CreateSessionOptions::default()
            .with_session_id(SessionId::new(session_id.clone()))
            .with_model(config.session_model())
            .with_system_message(SystemMessageConfig::new().with_content(instructions))
            .with_enable_config_discovery(false)
            .with_working_directory(&config.data_dir)
            .with_tools(|t| {
                t.with_definitions(tools.definitions())
                    .with_available_tools([TOOL_CUSTOMER, TOOL_CASE])
            })
            .with_permissions(|p| {
                p.approve_permissions_if(|d| d.kind == Some(PermissionRequestKind::CustomTool))
            });
        if !config.model_policy.is_empty() {
            let models = config.model_policy.clone();
            options = options.with_policy(|p| p.with_allowed_models(models));
        }
        if config.hook {
            let hook = Arc::new(TokenizationHook::new(
                Arc::clone(&vault),
                Arc::clone(&self.journal),
            ));
            options = options.with_hooks(|h| h.with_handlers(hook));
        }
        if let Some(byok) = &config.byok {
            let provider = NamedProviderConfig::new(&byok.provider, &byok.base_url)
                .with_provider_type("openai")
                .with_api_key(&byok.api_key);
            let model = ProviderModelConfig::new(&byok.model, &byok.provider);
            let name = byok.provider.clone();
            options = options
                .with_github(|g| g.with_capi(CapiSessionOptions::new().with_enabled(false)))
                .with_inference(|i| {
                    i.with_providers(vec![provider])
                        .with_models(vec![model])
                        .with_default_provider(name)
                });
        }

        let session = self
            .client
            .create_session(options)
            .await
            .context("utworzenie sesji")?;

        let session_errors = Arc::new(Mutex::new(Vec::<String>::new()));
        let mut events = session.subscribe();
        let collector = tokio::spawn({
            let errors = Arc::clone(&session_errors);
            async move {
                while let Ok(event) = events.recv().await {
                    tracing::debug!(typ = %event.event_type, "zdarzenie sesji");
                    if event.event_type == "session.error" {
                        let message = event
                            .data
                            .get("message")
                            .and_then(Value::as_str)
                            .unwrap_or("nieznany błąd sesji")
                            .to_owned();
                        errors
                            .lock()
                            .unwrap_or_else(std::sync::PoisonError::into_inner)
                            .push(message);
                    }
                }
            }
        });

        let reply = session
            .send_and_wait(MessageOptions::new(prompt).with_wait_timeout(config.timeout))
            .await;
        if reply.is_err() {
            tokio::time::sleep(Duration::from_millis(300)).await;
        }
        collector.abort();
        let _ = session.disconnect().await;

        let (tokenized_reply, error) = match reply {
            Ok(event) => {
                let text = event
                    .as_ref()
                    .and_then(|e| e.data.get("content"))
                    .and_then(Value::as_str)
                    .map(str::to_owned);
                let errors = session_errors
                    .lock()
                    .unwrap_or_else(std::sync::PoisonError::into_inner)
                    .join("; ");
                let error = (text.is_none() && !errors.is_empty()).then_some(errors);
                (text, error)
            }
            Err(error) => {
                let errors = session_errors
                    .lock()
                    .unwrap_or_else(std::sync::PoisonError::into_inner)
                    .join("; ");
                let description = if errors.is_empty() || error.to_string().contains(&errors) {
                    error.to_string()
                } else {
                    format!("{error}; zdarzenia sesji: {errors}")
                };
                (None, Some(description))
            }
        };

        Ok(Outcome {
            id: id.to_owned(),
            session: session_id.clone(),
            employee_reply: tokenized_reply.as_deref().map(|t| vault.restore(t)),
            tokenized_reply,
            cases: tools.cases(),
            received_pesels: tools.received_pesels(),
            token_count: vault.token_count(),
            counters: self.guardian.counters(&session_id),
            error,
        })
    }

    pub async fn stop(self) -> anyhow::Result<()> {
        let result = self
            .client
            .stop()
            .await
            .map_err(|e| anyhow::anyhow!("zatrzymanie klienta: {e}"));
        if self.config.remove_data_dir {
            let _ = std::fs::remove_dir_all(&self.config.data_dir);
        }
        result
    }
}

fn millis() -> u128 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(0, |d| d.as_millis())
}

/// Zmienna `COPILOT_CLI_PATH` wskazująca samodzielny `copilot.exe` przesłania wbudowany runtime
/// i psuje start w procesie, więc usuwamy ją dla bieżącego procesu (jednorazowo, przed startem klienta).
fn remove_runtime_env_var() {
    static ONCE: Once = Once::new();
    ONCE.call_once(|| {
        // SAFETY: wywoływane raz, zanim host uruchomi runtime; nic innego w tym programie nie modyfikuje środowiska.
        unsafe { std::env::remove_var("COPILOT_CLI_PATH") };
    });
}
