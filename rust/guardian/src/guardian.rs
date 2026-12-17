//! Strażnik na drucie: `models.requestHandler` skanuje treść każdego żądania do modelu,
//! maskuje albo blokuje dane osobowe, odrzuca modele spoza listy i liczy żądania oraz bajty na sesję.

use std::collections::HashMap;
use std::fmt;
use std::sync::{Arc, Mutex, OnceLock};

use async_trait::async_trait;
use clap::ValueEnum;
use copilot_sdk::copilot_request_handler::{
    CopilotHttpRequest, CopilotHttpResponse, CopilotRequestContext, CopilotRequestError,
    CopilotRequestHandler, CopilotRequestTransport, CopilotWebSocketForwarder,
    CopilotWebSocketHandler, CopilotWebSocketMessage, CopilotWebSocketResponse, forward_http,
};
use regex::Regex;
use serde_json::Value;

use crate::journal::{Journal, Layer};
use crate::pii::{Kind, Tokenization, Vault, describe, detect};

const OUTSIDE_SESSION: &str = "(poza sesją)";

/// Wynik przeglądu żądania JSON napis po napisie.
struct JsonReview {
    /// Treść, w której zmienione napisy zapisano ponownie; reszta bajtów bez zmian.
    text: String,
    replaced: Vec<Kind>,
    /// Dane osobowe poza napisami (np. PESEL zapisany jako liczba), których nie da się zastąpić tokenem.
    outside_strings: Vec<Kind>,
}

/// Dane w JSON-ie trzeba oceniać po zdekodowaniu napisów: w surowej treści `\n` albo `\u00a0`
/// kończą się literą lub cyfrą i przesłaniałyby początek IBAN-u, PESEL-u czy adresu e-mail.
/// `Ok(None)` oznacza, że treść nie jest JSON-em.
fn review_json(
    text: &str,
    mut process: impl FnMut(&str) -> Tokenization,
) -> Result<Option<JsonReview>, String> {
    static STRINGS: OnceLock<Regex> = OnceLock::new();
    if serde_json::from_str::<Value>(text).is_err() {
        return Ok(None);
    }
    let strings =
        STRINGS.get_or_init(|| Regex::new(r#""(?:[^"\\]|\\.)*""#).expect("poprawny wzorzec"));

    let mut result = String::with_capacity(text.len());
    let mut replaced = Vec::new();
    let mut previous_end = 0;
    for literal in strings.find_iter(text) {
        let string: String = serde_json::from_str(literal.as_str())
            .map_err(|_| "napis JSON nie daje się zdekodować, nie można go zweryfikować")?;
        let tokenization = process(&string);
        if tokenization.replaced.is_empty() {
            continue;
        }
        result.push_str(&text[previous_end..literal.start()]);
        result.push_str(
            &serde_json::to_string(&tokenization.text)
                .map_err(|_| "nie można zapisać zamaskowanego napisu JSON")?,
        );
        previous_end = literal.end();
        replaced.extend(tokenization.replaced);
    }
    result.push_str(&text[previous_end..]);

    let outside_strings = detect(&strings.replace_all(text, r#""""#))
        .iter()
        .map(|d| d.kind)
        .collect();
    Ok(Some(JsonReview {
        text: result,
        replaced,
        outside_strings,
    }))
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, ValueEnum)]
pub enum Mode {
    /// Podmienia wykryte wartości na tokeny i ostrzega w logu.
    #[value(name = "maskuj")]
    Mask,
    /// Odrzuca żądanie; tura kończy się błędem.
    #[value(name = "blokuj")]
    Block,
}

impl fmt::Display for Mode {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match self {
            Self::Mask => "Maskuj",
            Self::Block => "Blokuj",
        })
    }
}

/// Liczniki ruchu do modelu w jednej sesji.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Counters {
    pub requests: u64,
    pub bytes: u64,
    pub masked: u64,
    pub blocked: u64,
    pub rejected_models: u64,
    pub http: u64,
    pub websocket: u64,
}

struct Shared {
    mode: Mode,
    allowed_models: Option<Vec<String>>,
    default_vault: Arc<Vault>,
    sessions: Mutex<HashMap<String, Arc<Vault>>>,
    counters: Mutex<HashMap<String, Counters>>,
    journal: Arc<Journal>,
}

/// Handler żądań do modelu; klonowanie jest tanie (stan jest współdzielony).
#[derive(Clone)]
pub struct Guardian {
    shared: Arc<Shared>,
}

impl Guardian {
    pub fn new(mode: Mode, journal: Arc<Journal>) -> Self {
        Self {
            shared: Arc::new(Shared {
                mode,
                allowed_models: None,
                default_vault: Arc::new(Vault::new()),
                sessions: Mutex::default(),
                counters: Mutex::default(),
                journal,
            }),
        }
    }

    /// Lista dozwolonych modeli (dokładne identyfikatory; wpis `dostawca/model` dopuszcza też `model`).
    pub fn with_allowed_models(self, models: Vec<String>) -> Self {
        let shared = Arc::try_unwrap(self.shared)
            .unwrap_or_else(|_| panic!("lista modeli ustawiana przed udostępnieniem strażnika"));
        Self {
            shared: Arc::new(Shared {
                allowed_models: Some(models),
                ..shared
            }),
        }
    }

    /// Przypisuje sesji jej skarbiec, żeby token na drucie zgadzał się z tokenem z wejścia i narzędzi.
    pub fn register_session(&self, session: &str, vault: Arc<Vault>) {
        self.shared
            .sessions
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .insert(session.to_owned(), vault);
    }

    pub fn counters(&self, session: &str) -> Counters {
        self.shared
            .counters
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .get(session)
            .cloned()
            .unwrap_or_default()
    }

    /// Sprawdza treść jednego żądania. `Ok` zawiera treść do wysłania (zamaskowaną lub bez zmian),
    /// `Err` to czytelny powód odrzucenia.
    pub fn check(&self, session: Option<&str>, body: &[u8]) -> Result<Vec<u8>, String> {
        let key = session.unwrap_or(OUTSIDE_SESSION);
        let number = self.update_counters(key, |c| {
            c.requests += 1;
            c.bytes += body.len() as u64;
            c.requests
        });

        let Ok(text) = std::str::from_utf8(body) else {
            return Err(self.block(
                session,
                number,
                "treść nie jest poprawnym UTF-8, nie można jej zweryfikować".to_owned(),
            ));
        };

        if tracing::enabled!(tracing::Level::DEBUG)
            && let Ok(json) = serde_json::from_str::<Value>(text)
        {
            tracing::debug!(numer = number, typ = ?json.get("type"), model = ?json.get("model"), "treść żądania do modelu");
        }

        if let Some(model) = self.disallowed_model(text) {
            self.update_counters(key, |c| c.rejected_models += 1);
            let reason =
                format!("żądanie nr {number} odrzucono: model {model} spoza listy dozwolonych");
            self.shared
                .journal
                .record(Layer::Wire, session, reason.clone());
            return Err(reason);
        }

        match self.shared.mode {
            Mode::Block => {
                let kinds = match review_json(text, |string| Tokenization {
                    text: string.to_owned(),
                    replaced: detect(string).iter().map(|d| d.kind).collect(),
                }) {
                    Ok(Some(review)) => [review.replaced, review.outside_strings].concat(),
                    Ok(None) => detect(text).iter().map(|d| d.kind).collect(),
                    Err(reason) => return Err(self.block(session, number, reason)),
                };
                if kinds.is_empty() {
                    return Ok(body.to_vec());
                }
                Err(self.block(
                    session,
                    number,
                    format!("wykryto dane osobowe ({})", describe(&kinds)),
                ))
            }
            Mode::Mask => {
                let vault = self.session_vault(key);
                let (new_body, replaced) = match review_json(text, |string| vault.tokenize(string))
                {
                    Ok(Some(review)) if !review.outside_strings.is_empty() => {
                        let reason = format!(
                            "dane osobowe poza napisem JSON ({}), nie można ich zamaskować",
                            describe(&review.outside_strings)
                        );
                        return Err(self.block(session, number, reason));
                    }
                    Ok(Some(review)) => (review.text, review.replaced),
                    Ok(None) => {
                        let result = vault.tokenize(text);
                        (result.text, result.replaced)
                    }
                    Err(reason) => return Err(self.block(session, number, reason)),
                };
                if replaced.is_empty() {
                    return Ok(body.to_vec());
                }
                self.update_counters(key, |c| c.masked += replaced.len() as u64);
                self.shared.journal.record(
                    Layer::Wire,
                    session,
                    format!("zamaskowano {} w żądaniu nr {number}", describe(&replaced)),
                );
                Ok(new_body.into_bytes())
            }
        }
    }

    fn block(&self, session: Option<&str>, number: u64, reason: String) -> String {
        self.update_counters(session.unwrap_or(OUTSIDE_SESSION), |c| c.blocked += 1);
        let message = format!("żądanie nr {number} zablokowano: {reason}");
        self.shared
            .journal
            .record(Layer::Wire, session, message.clone());
        message
    }

    fn update_counters<T>(&self, session: &str, update: impl FnOnce(&mut Counters) -> T) -> T {
        let mut counters = self
            .shared
            .counters
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        update(counters.entry(session.to_owned()).or_default())
    }

    fn session_vault(&self, session: &str) -> Arc<Vault> {
        self.shared
            .sessions
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .get(session)
            .cloned()
            .unwrap_or_else(|| Arc::clone(&self.shared.default_vault))
    }

    /// Zwraca nazwę modelu z żądania, jeśli lista dozwolonych jest ustawiona i go nie zawiera.
    fn disallowed_model(&self, text: &str) -> Option<String> {
        let allowed = self.shared.allowed_models.as_ref()?;
        let json: Value = serde_json::from_str(text).ok()?;
        let model = json.get("model")?.as_str()?;
        let is_allowed = allowed
            .iter()
            .any(|a| a == model || a.rsplit_once('/').is_some_and(|(_, name)| name == model));
        (!is_allowed).then(|| model.to_owned())
    }
}

#[async_trait]
impl CopilotRequestHandler for Guardian {
    async fn send_request(
        &self,
        mut request: CopilotHttpRequest,
        ctx: &CopilotRequestContext,
    ) -> Result<CopilotHttpResponse, CopilotRequestError> {
        let session = ctx.session_id.as_deref();
        self.update_counters(session.unwrap_or(OUTSIDE_SESSION), |c| c.http += 1);
        tracing::debug!(url = %request.url, metoda = %request.method, bajty = request.body.len(), "żądanie HTTP do modelu");
        if !request.body.is_empty() {
            let compressed = request
                .headers
                .get("content-encoding")
                .is_some_and(|v| !v.as_bytes().eq_ignore_ascii_case(b"identity"));
            if compressed {
                let reason =
                    "treść żądania jest skompresowana, nie można jej zweryfikować".to_owned();
                self.shared
                    .journal
                    .record(Layer::Wire, session, reason.clone());
                return Err(CopilotRequestError::message(reason));
            }
            request.body = self
                .check(session, &request.body)
                .map_err(CopilotRequestError::message)?;
        }
        forward_http(request).await
    }

    async fn open_websocket(
        &self,
        ctx: &CopilotRequestContext,
        response: CopilotWebSocketResponse,
    ) -> Result<Box<dyn CopilotWebSocketHandler>, CopilotRequestError> {
        debug_assert_eq!(ctx.transport, CopilotRequestTransport::WebSocket);
        self.update_counters(ctx.session_id.as_deref().unwrap_or(OUTSIDE_SESSION), |c| {
            c.websocket += 1;
        });
        tracing::debug!(url = %ctx.url, "połączenie WebSocket do modelu");
        let forwarder = CopilotWebSocketForwarder::builder(ctx.url.clone(), ctx.headers.clone())
            .connect(response)
            .await?;
        Ok(Box::new(GuardianWebSocket {
            guardian: self.clone(),
            forwarder,
        }))
    }
}

/// Połączenie WebSocket: każda wiadomość do modelu przechodzi przez te same kontrole co żądanie HTTP.
struct GuardianWebSocket {
    guardian: Guardian,
    forwarder: CopilotWebSocketForwarder,
}

impl GuardianWebSocket {
    async fn forward(
        &self,
        session: Option<&str>,
        message: CopilotWebSocketMessage,
    ) -> Result<(), CopilotRequestError> {
        let data = self
            .guardian
            .check(session, &message.data)
            .map_err(CopilotRequestError::message)?;
        self.forwarder
            .send_request_message(CopilotWebSocketMessage {
                data,
                binary: message.binary,
            })
            .await
    }
}

#[async_trait]
impl CopilotWebSocketHandler for GuardianWebSocket {
    async fn send_request_message(
        &self,
        message: CopilotWebSocketMessage,
    ) -> Result<(), CopilotRequestError> {
        self.forward(None, message).await
    }

    async fn send_request_message_with_context(
        &self,
        message: CopilotWebSocketMessage,
        ctx: &CopilotRequestContext,
    ) -> Result<(), CopilotRequestError> {
        self.forward(ctx.session_id.as_deref(), message).await
    }

    async fn close(&self) -> Result<(), CopilotRequestError> {
        self.forwarder.close().await
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const PESEL: &str = "50412300014";

    fn guardian(mode: Mode) -> (Guardian, Arc<Journal>) {
        let journal = Arc::new(Journal::new());
        (Guardian::new(mode, Arc::clone(&journal)), journal)
    }

    fn body(string: &str) -> Vec<u8> {
        string.as_bytes().to_vec()
    }

    fn as_text(bytes: Vec<u8>) -> String {
        String::from_utf8(bytes).expect("UTF-8")
    }

    #[test]
    fn masks_pesel_and_logs_request_number() {
        let (guardian, journal) = guardian(Mode::Mask);
        let input = format!(r#"{{"messages":[{{"role":"user","content":"PESEL {PESEL}"}}]}}"#);

        let result = as_text(
            guardian
                .check(Some("s1"), &body(&input))
                .expect("maskowanie"),
        );

        assert_eq!(
            result,
            r#"{"messages":[{"role":"user","content":"PESEL ‹PESEL_1›"}]}"#
        );
        let events = journal.from_layer(Layer::Wire);
        assert_eq!(events.len(), 1);
        assert_eq!(events[0].message, "zamaskowano 1 PESEL w żądaniu nr 1");
        assert_eq!(guardian.counters("s1").masked, 1);
    }

    #[test]
    fn wire_token_matches_token_from_session_vault() {
        let (guardian, _) = guardian(Mode::Mask);
        let vault = Arc::new(Vault::new());
        vault.tokenize("87470400251");
        vault.tokenize(PESEL);
        guardian.register_session("s1", Arc::clone(&vault));

        let result = as_text(
            guardian
                .check(Some("s1"), &body(&format!("\"{PESEL}\"")))
                .expect("maskowanie"),
        );

        assert_eq!(result, "\"‹PESEL_2›\"");
        assert_eq!(vault.resolve("‹PESEL_2›").as_deref(), Some(PESEL));
    }

    #[test]
    fn request_without_personal_data_passes_unchanged() {
        let (guardian, journal) = guardian(Mode::Mask);
        let input = r#"{"model":"gpt","messages":[{"content":"Klient ‹PESEL_1› pyta o kartę 50412300015"}]}"#;

        let result = guardian
            .check(Some("s1"), &body(input))
            .expect("przepuszczenie");

        assert_eq!(result, body(input));
        assert!(journal.events().is_empty());
    }

    #[test]
    fn block_mode_rejects_request_with_pesel_and_does_not_change_vault() {
        let (guardian, journal) = guardian(Mode::Block);

        let error = guardian
            .check(
                Some("s1"),
                &body(&format!("{{\"content\":\"PESEL {PESEL}\"}}")),
            )
            .expect_err("żądanie powinno zostać zablokowane");

        assert!(
            error.contains("zablokowano") && error.contains("1 PESEL"),
            "{error}"
        );
        assert_eq!(guardian.counters("s1").blocked, 1);
        assert_eq!(journal.from_layer(Layer::Wire).len(), 1);
        assert_eq!(guardian.shared.default_vault.token_count(), 0);
    }

    #[test]
    fn block_mode_passes_request_with_tokens_only() {
        let (guardian, _) = guardian(Mode::Block);
        let input = body(r#"{"content":"Klient ‹PESEL_1›"}"#);
        assert_eq!(guardian.check(Some("s1"), &input), Ok(input));
    }

    #[test]
    fn rejects_model_outside_allowed_list() {
        let (base, journal) = guardian(Mode::Mask);
        let guardian = base.with_allowed_models(vec!["gpt-ok".into(), "dostawca/inny".into()]);

        assert!(
            guardian
                .check(Some("s1"), &body(r#"{"model":"gpt-ok"}"#))
                .is_ok()
        );
        assert!(
            guardian
                .check(Some("s1"), &body(r#"{"model":"inny"}"#))
                .is_ok()
        );
        let error = guardian
            .check(Some("s1"), &body(r#"{"model":"gpt-zly"}"#))
            .expect_err("model spoza listy");

        assert!(
            error.contains("gpt-zly") && error.contains("spoza listy"),
            "{error}"
        );
        assert!(
            guardian
                .check(Some("s1"), &body(r#"{"model":"obcy/gpt-ok"}"#))
                .is_err()
        );
        assert_eq!(guardian.counters("s1").rejected_models, 2);
        assert_eq!(journal.from_layer(Layer::Wire).len(), 2);
    }

    #[test]
    fn counts_requests_and_bytes_per_session() {
        let (guardian, _) = guardian(Mode::Mask);
        guardian.check(Some("a"), &body("12345")).expect("a1");
        guardian.check(Some("a"), &body("123")).expect("a2");
        guardian.check(Some("b"), &body("1")).expect("b1");
        guardian.check(None, &body("12")).expect("bez sesji");

        let a = guardian.counters("a");
        assert_eq!((a.requests, a.bytes), (2, 8));
        let b = guardian.counters("b");
        assert_eq!((b.requests, b.bytes), (1, 1));
        assert_eq!(guardian.counters(OUTSIDE_SESSION).requests, 1);
    }

    #[test]
    fn non_utf8_body_is_rejected_in_both_modes() {
        for mode in [Mode::Mask, Mode::Block] {
            let (guardian, _) = guardian(mode);
            let error = guardian
                .check(Some("s1"), &[0xff, 0xfe, 0x00])
                .expect_err("nie można zweryfikować");
            assert!(error.contains("UTF-8"), "{error}");
        }
    }

    #[test]
    fn masking_number_in_json_ends_with_block_instead_of_broken_request() {
        let (guardian, _) = guardian(Mode::Mask);
        let error = guardian
            .check(Some("s1"), &body(&format!("{{\"pesel\":{PESEL}}}")))
            .expect_err("liczba zamieniona na token psuje JSON");
        assert!(error.contains("zablokowano"), "{error}");
    }

    #[test]
    fn iban_and_email_after_newline_are_masked_on_wire() {
        let (guardian, journal) = guardian(Mode::Mask);
        let input = r#"{"content":"Rachunek:\nPL94000000001234567890123456\nMail:\njan@example.com","n":1}"#;

        let result = as_text(
            guardian
                .check(Some("s1"), &body(input))
                .expect("maskowanie"),
        );

        assert_eq!(
            result,
            r#"{"content":"Rachunek:\n‹IBAN_1›\nMail:\n‹EMAIL_1›","n":1}"#
        );
        assert_eq!(
            journal.from_layer(Layer::Wire)[0].message,
            "zamaskowano 1 IBAN, 1 EMAIL w żądaniu nr 1"
        );
    }

    #[test]
    fn block_mode_detects_iban_after_newline() {
        let (guardian, _) = guardian(Mode::Block);
        let error = guardian
            .check(
                Some("s1"),
                &body(r#"{"content":"Rachunek:\nPL94000000001234567890123456"}"#),
            )
            .expect_err("IBAN po \\n musi zostać zatrzymany");
        assert!(error.contains("1 IBAN"), "{error}");
    }

    #[test]
    fn pesel_after_unicode_escape_in_json_is_masked() {
        let (guardian, _) = guardian(Mode::Mask);
        let input = format!(r#"{{"content":"nr\u00a0{PESEL}"}}"#);

        let result = as_text(
            guardian
                .check(Some("s1"), &body(&input))
                .expect("maskowanie"),
        );

        assert_eq!(result, "{\"content\":\"nr\u{a0}‹PESEL_1›\"}");
    }
}
