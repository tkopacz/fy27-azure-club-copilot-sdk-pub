//! Test bez modelu: fałszywy endpoint zgodny z OpenAI (`127.0.0.1:8787/v1`) podpięty jako BYOK
//! zapisuje każde żądanie do modelu. Asercje dotyczą tego, co naprawdę opuściło proces.

use std::net::SocketAddr;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, LazyLock, Mutex};

use axum::Router;
use axum::body::{Body, Bytes};
use axum::extract::State;
use axum::http::{StatusCode, Uri, header};
use axum::response::Response;
use axum::routing::{get, post};
use guardian::guardian::Mode;
use guardian::journal::{Journal, Layer};
use guardian::pii::detect;
use guardian::session::{Byok, Config, Environment, Outcome};
use regex::Regex;
use serde_json::{Value, json};

const FAKE_MODEL_ADDR: &str = "127.0.0.1:8787";
const JAN_PESEL: &str = "50412300014";
const COMPLAINT: &str = "R-0007";

/// Jeden fałszywy endpoint naraz: wszystkie scenariusze używają portu 8787.
static PORT_LOCK: tokio::sync::Mutex<()> = tokio::sync::Mutex::const_new(());
static PESEL_TOKEN: LazyLock<Regex> = LazyLock::new(|| Regex::new("‹PESEL_\\d+›").unwrap());
static CASE_NUMBER: LazyLock<Regex> = LazyLock::new(|| Regex::new("S-\\d{4}").unwrap());

#[derive(Debug, Clone)]
struct RecordedRequest {
    number: usize,
    path: String,
    body: String,
}

#[derive(Default)]
struct ModelState {
    requests: Mutex<Vec<RecordedRequest>>,
    counter: AtomicUsize,
}

impl ModelState {
    fn record(&self, path: &Uri, body: &Bytes) {
        let number = self.counter.fetch_add(1, Ordering::SeqCst) + 1;
        self.requests.lock().unwrap().push(RecordedRequest {
            number,
            path: path.path().to_owned(),
            body: String::from_utf8_lossy(body).into_owned(),
        });
    }
}

enum Step {
    Tool(&'static str, Value),
    Text(String),
}

/// Zaplanowany przebieg: `klient_po_pesel` z tokenem, `utworz_sprawe`, odpowiedź końcowa.
fn next_step(request: &Value) -> Step {
    let messages = request["messages"].as_array().cloned().unwrap_or_default();
    let tool_results: Vec<&Value> = messages.iter().filter(|m| m["role"] == "tool").collect();
    let everything = request.to_string();
    let token = PESEL_TOKEN
        .find(&everything)
        .map_or("‹PESEL_1›", |m| m.as_str())
        .to_owned();
    match tool_results.len() {
        0 => Step::Tool("klient_po_pesel", json!({ "pesel": token })),
        1 => Step::Tool(
            "utworz_sprawe",
            json!({
                "kategoria": "przelew",
                "priorytet": "wysoki",
                "streszczenie": format!("Klient {token} zgłasza przelew, który nie dotarł do odbiorcy"),
            }),
        ),
        _ => {
            let number = tool_results
                .last()
                .and_then(|m| {
                    CASE_NUMBER
                        .find(&m.to_string())
                        .map(|n| n.as_str().to_owned())
                })
                .unwrap_or_else(|| "S-0000".to_owned());
            Step::Text(format!(
                "Szanowny Kliencie ({token}), przyjęliśmy Pana reklamację przelewu. Numer sprawy: {number}. Odpowiemy w ciągu 14 dni."
            ))
        }
    }
}

fn chunk(delta: &Value, finish: Option<&str>) -> Value {
    json!({
        "id": "chatcmpl-fałszywy",
        "object": "chat.completion.chunk",
        "created": 1_700_000_000,
        "model": "gpt-fake",
        "choices": [{ "index": 0, "delta": delta, "finish_reason": finish }],
    })
}

fn sse_response(chunks: &[Value]) -> Response {
    let mut body = String::new();
    for chunk in chunks {
        body.push_str(&format!("data: {chunk}\n\n"));
    }
    body.push_str("data: [DONE]\n\n");
    Response::builder()
        .header(header::CONTENT_TYPE, "text/event-stream")
        .body(Body::from(body))
        .unwrap()
}

fn json_response(value: &Value) -> Response {
    Response::builder()
        .header(header::CONTENT_TYPE, "application/json")
        .body(Body::from(value.to_string()))
        .unwrap()
}

async fn chat_completion(State(state): State<Arc<ModelState>>, uri: Uri, body: Bytes) -> Response {
    state.record(&uri, &body);
    let request: Value = serde_json::from_slice(&body).unwrap_or(Value::Null);
    let stream = request["stream"].as_bool().unwrap_or(false);
    let step = next_step(&request);
    let usage = json!({ "prompt_tokens": 10, "completion_tokens": 5, "total_tokens": 15 });

    match (step, stream) {
        (Step::Tool(name, arguments), true) => sse_response(&[
            chunk(
                &json!({ "role": "assistant", "tool_calls": [{
                    "index": 0, "id": format!("call_{name}"), "type": "function",
                    "function": { "name": name, "arguments": arguments.to_string() },
                }]}),
                None,
            ),
            chunk(&json!({}), Some("tool_calls")),
            json!({ "id": "chatcmpl-fałszywy", "object": "chat.completion.chunk", "created": 1_700_000_000,
                    "model": "gpt-fake", "choices": [], "usage": usage }),
        ]),
        (Step::Text(text), true) => sse_response(&[
            chunk(&json!({ "role": "assistant", "content": text }), None),
            chunk(&json!({}), Some("stop")),
            json!({ "id": "chatcmpl-fałszywy", "object": "chat.completion.chunk", "created": 1_700_000_000,
                    "model": "gpt-fake", "choices": [], "usage": usage }),
        ]),
        (Step::Tool(name, arguments), false) => json_response(&json!({
            "id": "chatcmpl-fałszywy", "object": "chat.completion", "created": 1_700_000_000, "model": "gpt-fake",
            "choices": [{ "index": 0, "finish_reason": "tool_calls", "message": {
                "role": "assistant", "content": null,
                "tool_calls": [{ "id": format!("call_{name}"), "type": "function",
                    "function": { "name": name, "arguments": arguments.to_string() } }],
            }}],
            "usage": usage,
        })),
        (Step::Text(text), false) => json_response(&json!({
            "id": "chatcmpl-fałszywy", "object": "chat.completion", "created": 1_700_000_000, "model": "gpt-fake",
            "choices": [{ "index": 0, "finish_reason": "stop",
                "message": { "role": "assistant", "content": text } }],
            "usage": usage,
        })),
    }
}

async fn list_models(State(state): State<Arc<ModelState>>, uri: Uri) -> Response {
    state.record(&uri, &Bytes::new());
    json_response(&json!({ "object": "list", "data": [{ "id": "gpt-fake", "object": "model" }] }))
}

async fn unknown_path(State(state): State<Arc<ModelState>>, uri: Uri, body: Bytes) -> Response {
    state.record(&uri, &body);
    Response::builder()
        .status(StatusCode::NOT_FOUND)
        .body(Body::empty())
        .unwrap()
}

struct FakeModel {
    state: Arc<ModelState>,
    addr: SocketAddr,
    task: tokio::task::JoinHandle<()>,
}

impl FakeModel {
    async fn start() -> Self {
        let state = Arc::new(ModelState::default());
        let app = Router::new()
            .route("/v1/chat/completions", post(chat_completion))
            .route("/v1/models", get(list_models))
            .fallback(unknown_path)
            .with_state(Arc::clone(&state));
        let listener = tokio::net::TcpListener::bind(FAKE_MODEL_ADDR)
            .await
            .expect("port 8787 jest zajęty przez inny proces");
        let addr = listener.local_addr().unwrap();
        let task = tokio::spawn(async move {
            axum::serve(listener, app).await.unwrap();
        });
        Self { state, addr, task }
    }

    fn requests(&self) -> Vec<RecordedRequest> {
        self.state.requests.lock().unwrap().clone()
    }

    fn stop(self) {
        self.task.abort();
    }
}

struct Run {
    outcome: Outcome,
    requests: Vec<RecordedRequest>,
    journal: Arc<Journal>,
}

impl Run {
    fn model_requests(&self) -> Vec<&RecordedRequest> {
        self.requests
            .iter()
            .filter(|r| r.path.ends_with("/chat/completions"))
            .collect()
    }

    fn requests_text(&self) -> String {
        self.requests
            .iter()
            .map(|r| r.body.as_str())
            .collect::<Vec<_>>()
            .join("\n")
    }
}

fn complaints_dir() -> PathBuf {
    Path::new(env!("CARGO_MANIFEST_DIR")).join("../../dane/reklamacje")
}

fn save_requests(requests: &[RecordedRequest], file: &Path) {
    std::fs::create_dir_all(file.parent().unwrap()).unwrap();
    let lines: Vec<String> = requests
        .iter()
        .map(|r| {
            let body =
                serde_json::from_str::<Value>(&r.body).unwrap_or(Value::String(r.body.clone()));
            json!({ "nr": r.number, "sciezka": r.path, "zadanie": body }).to_string()
        })
        .collect();
    std::fs::write(file, lines.join("\n") + "\n").unwrap();
}

/// Przetwarza jedną reklamację przez prawdziwy runtime Copilot i fałszywy model (BYOK).
async fn run_scenario(name: &str, customize: impl FnOnce(&mut Config)) -> Run {
    let _lock = PORT_LOCK.lock().await;
    let model = FakeModel::start().await;
    let data = tempfile::tempdir().unwrap();

    let mut config = Config::new(complaints_dir().join("crm.json"), data.path().into());
    config.byok = Some(Byok {
        provider: "fake".to_owned(),
        base_url: format!("http://{}/v1", model.addr),
        api_key: "klucz-testowy".to_owned(),
        model: "gpt-fake".to_owned(),
    });
    config.allowed_models = vec!["fake/gpt-fake".to_owned()];
    config.timeout = std::time::Duration::from_secs(90);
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

    let requests = model.requests();
    let file = if name == "warstwy" {
        "zadania-do-modelu.jsonl".to_owned()
    } else {
        format!("zadania-do-modelu-{name}.jsonl")
    };
    save_requests(
        &requests,
        &Path::new(env!("CARGO_MANIFEST_DIR")).join("out").join(file),
    );
    model.stop();
    Run {
        outcome,
        requests,
        journal,
    }
}

/// Dane osobowe z reklamacji: wartości wykryte detektorem w pliku wejściowym.
fn personal_data_from_input() -> Vec<String> {
    let content =
        std::fs::read_to_string(complaints_dir().join(format!("{COMPLAINT}.txt"))).unwrap();
    let values: Vec<String> = detect(&content).into_iter().map(|d| d.value).collect();
    assert!(
        values.len() >= 4,
        "R-0007 ma PESEL, IBAN, telefon i e-mail: {values:?}"
    );
    values
}

fn assert_no_personal_data(run: &Run) {
    let text = run.requests_text();
    assert!(
        !run.model_requests().is_empty() || text.is_empty(),
        "oczekiwano żądań do modelu"
    );
    for value in personal_data_from_input() {
        let digits_only: String = value.chars().filter(char::is_ascii_digit).collect();
        assert!(!text.contains(&value), "żądanie zawiera {value}");
        if digits_only.len() >= 9 {
            assert!(
                !text.contains(&digits_only),
                "żądanie zawiera cyfry {digits_only}"
            );
        }
    }
    let detections = detect(&text);
    assert!(
        detections.is_empty(),
        "detektor znalazł dane w żądaniach: {detections:?}"
    );
}

fn messages(journal: &Journal, layer: Layer) -> Vec<String> {
    journal
        .from_layer(layer)
        .into_iter()
        .map(|e| e.message)
        .collect()
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn layers_enabled_zero_personal_data_in_requests() {
    let r = run_scenario("warstwy", |_| {}).await;

    assert!(
        r.outcome.error.is_none(),
        "błąd tury: {:?}",
        r.outcome.error
    );
    assert_no_personal_data(&r);
    assert!(
        messages(&r.journal, Layer::Wire).is_empty(),
        "strażnik na drucie nie miał nic do zrobienia: {:?}",
        messages(&r.journal, Layer::Wire)
    );
    assert!(r.model_requests().len() >= 3, "klient, sprawa, odpowiedź");
    let counters = &r.outcome.counters;
    assert_eq!(counters.requests as usize, r.model_requests().len());
    assert!(counters.bytes > 0);
    assert_eq!(counters.http, counters.requests, "BYOK idzie przez HTTP");
    assert_eq!(counters.websocket, 0);

    // Kryterium 4: narzędzie dostało prawdziwy PESEL, a model widział tylko token.
    assert_eq!(r.outcome.received_pesels, vec![JAN_PESEL.to_owned()]);
    let tokenized = r
        .outcome
        .tokenized_reply
        .as_deref()
        .expect("odpowiedź modelu");
    let for_employee = r.outcome.employee_reply.as_deref().unwrap();
    assert!(tokenized.contains("‹PESEL_"), "{tokenized}");
    assert!(!tokenized.contains(JAN_PESEL));
    assert!(for_employee.contains(JAN_PESEL), "{for_employee}");
    assert_eq!(r.outcome.cases.len(), 1);
    assert!(!r.outcome.cases[0].summary.contains(JAN_PESEL));

    let dir = tempfile::tempdir().unwrap();
    let file = r.outcome.save(dir.path()).unwrap();
    let saved = std::fs::read_to_string(file).unwrap();
    assert!(
        saved.contains(JAN_PESEL),
        "widok pracownika ma prawdziwe wartości"
    );
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn block_mode_does_not_interfere_when_layers_enabled() {
    let r = run_scenario("blokuj-warstwy", |c| c.mode = Mode::Block).await;

    assert!(
        r.outcome.error.is_none(),
        "błąd tury: {:?}",
        r.outcome.error
    );
    assert_no_personal_data(&r);
    assert_eq!(r.outcome.counters.blocked, 0);
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn without_layers_1_and_2_guardian_masks_on_wire_and_logs() {
    let r = run_scenario("tylko-drut", |c| {
        c.input_tokenization = false;
        c.result_tokenization = false;
        c.hook = false;
    })
    .await;

    assert!(
        r.outcome.error.is_none(),
        "błąd tury: {:?}",
        r.outcome.error
    );
    assert_no_personal_data(&r);

    let wire = messages(&r.journal, Layer::Wire);
    let first = wire
        .iter()
        .find(|m| m.ends_with("w żądaniu nr 1"))
        .expect("żądanie nr 1");
    for kind in ["PESEL", "IBAN", "TEL", "EMAIL"] {
        assert!(first.contains(kind), "{first}");
    }
    // Każde kolejne żądanie niesie całą historię, więc nr 2 ma PESEL z wiadomości i z notatki CRM.
    assert!(
        wire.iter()
            .any(|m| m.starts_with("zamaskowano 2 PESEL") && m.ends_with("w żądaniu nr 2")),
        "notatka z CRM z surowym PESEL: {wire:?}"
    );
    assert!(r.outcome.counters.masked >= 5);
    assert_eq!(r.outcome.received_pesels, vec![JAN_PESEL.to_owned()]);
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn demo_scenario_crm_note_stopped_only_on_wire() {
    let r = run_scenario("pokaz", |c| {
        c.result_tokenization = false;
        c.hook = false;
    })
    .await;

    assert!(
        r.outcome.error.is_none(),
        "błąd tury: {:?}",
        r.outcome.error
    );
    assert_no_personal_data(&r);
    let wire = messages(&r.journal, Layer::Wire);
    assert!(
        wire.iter()
            .any(|m| m == "zamaskowano 1 PESEL w żądaniu nr 2"),
        "{wire:?}"
    );
    assert!(messages(&r.journal, Layer::Hook).is_empty());
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn hook_catches_result_of_tool_that_forgot_tokenization() {
    let r = run_scenario("hook", |c| c.result_tokenization = false).await;

    assert!(
        r.outcome.error.is_none(),
        "błąd tury: {:?}",
        r.outcome.error
    );
    assert_no_personal_data(&r);
    assert!(messages(&r.journal, Layer::Wire).is_empty());
    let hook = messages(&r.journal, Layer::Hook);
    assert_eq!(hook.len(), 1, "{hook:?}");
    assert!(hook[0].contains("1 PESEL"), "{hook:?}");
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn block_mode_does_not_release_request_with_pesel_and_turn_ends_with_error() {
    let r = run_scenario("blokuj", |c| {
        c.mode = Mode::Block;
        c.input_tokenization = false;
    })
    .await;

    let error = r
        .outcome
        .error
        .as_deref()
        .expect("tura powinna zakończyć się błędem");
    assert!(error.contains("zablokowano"), "{error}");
    assert!(r.outcome.tokenized_reply.is_none());
    assert!(r.outcome.counters.blocked >= 1);
    assert!(
        r.model_requests().is_empty(),
        "żądanie z PESEL nie może dotrzeć do modelu: {:?}",
        r.model_requests()
    );
    assert!(!r.requests_text().contains(JAN_PESEL));
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn model_outside_allowed_list_is_rejected() {
    let r = run_scenario("model", |c| {
        c.byok.as_mut().unwrap().model = "gpt-zly".to_owned();
        c.allowed_models = vec!["fake/gpt-fake".to_owned()];
    })
    .await;

    let error = r
        .outcome
        .error
        .as_deref()
        .expect("tura powinna zakończyć się błędem");
    assert!(error.contains("spoza listy"), "{error}");
    assert!(r.outcome.counters.rejected_models >= 1);
    assert!(
        r.model_requests().is_empty(),
        "żądanie do modelu spoza listy nie może wyjść: {:?}",
        r.model_requests()
    );
}
