//! Narzędzia sesji i hook po narzędziu. Narzędzia dostają prawdziwe dane po stronie hosta,
//! a model widzi wyłącznie tokeny: argumenty rozwiązuje skarbiec, wyniki są tokenizowane.

use std::collections::HashMap;
use std::fmt;
use std::path::Path;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex};

use anyhow::Context;
use async_trait::async_trait;
use copilot_sdk::hooks::{HookContext, PostToolUseInput, PostToolUseOutput, SessionHooks};
use copilot_sdk::tool::define_tool;
use copilot_sdk::types::{Tool, ToolResult};
use schemars::JsonSchema;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};

use crate::journal::{Journal, Layer};
use crate::pii::{Vault, describe};

pub const TOOL_CUSTOMER: &str = "klient_po_pesel";
pub const TOOL_CASE: &str = "utworz_sprawe";

#[derive(Debug, Clone, Deserialize)]
pub struct CrmEntry {
    pub pesel: String,
    #[serde(rename = "klientId")]
    pub customer_id: String,
    #[serde(rename = "produkty")]
    pub products: Vec<String>,
    #[serde(rename = "notatka")]
    pub note: String,
}

/// CRM testowy: klienci wyszukiwani po PESEL.
#[derive(Debug, Default)]
pub struct Crm {
    entries: HashMap<String, CrmEntry>,
}

#[derive(Deserialize)]
struct CrmFile {
    #[serde(rename = "klienci")]
    customers: Vec<CrmEntry>,
}

impl Crm {
    pub fn from_entries(entries: Vec<CrmEntry>) -> Self {
        Self {
            entries: entries.into_iter().map(|e| (e.pesel.clone(), e)).collect(),
        }
    }

    pub fn load(path: &Path) -> anyhow::Result<Self> {
        let text = std::fs::read_to_string(path)
            .with_context(|| format!("nie można odczytać CRM: {}", path.display()))?;
        let file: CrmFile = serde_json::from_str(&text)
            .with_context(|| format!("niepoprawny CRM: {}", path.display()))?;
        Ok(Self::from_entries(file.customers))
    }

    pub fn find(&self, pesel: &str) -> Option<&CrmEntry> {
        self.entries.get(pesel)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, JsonSchema)]
#[schemars(rename = "Kategoria")]
pub enum Category {
    #[serde(rename = "karta")]
    Card,
    #[serde(rename = "przelew")]
    Transfer,
    #[serde(rename = "kredyt")]
    Loan,
    #[serde(rename = "konto")]
    Account,
    #[serde(rename = "inne")]
    Other,
}

impl fmt::Display for Category {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match self {
            Self::Card => "Karta",
            Self::Transfer => "Przelew",
            Self::Loan => "Kredyt",
            Self::Account => "Konto",
            Self::Other => "Inne",
        })
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, JsonSchema)]
#[schemars(rename = "Priorytet")]
pub enum Priority {
    #[serde(rename = "wysoki")]
    High,
    #[serde(rename = "normalny")]
    Normal,
}

impl fmt::Display for Priority {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match self {
            Self::High => "Wysoki",
            Self::Normal => "Normalny",
        })
    }
}

/// Sprawa w systemie reklamacji; streszczenie jest przechowywane w wersji z tokenami.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Case {
    #[serde(rename = "numer")]
    pub number: String,
    #[serde(rename = "kategoria")]
    pub category: Category,
    #[serde(rename = "priorytet")]
    pub priority: Priority,
    #[serde(rename = "streszczenie")]
    pub summary: String,
}

#[derive(Deserialize, JsonSchema)]
struct CustomerParams {
    /// Token PESEL klienta z treści reklamacji, np. ‹PESEL_1›. Nie podawaj cyfr.
    pesel: String,
}

#[derive(Deserialize, JsonSchema)]
struct CaseParams {
    /// Kategoria reklamacji.
    #[serde(rename = "kategoria")]
    category: Category,
    /// Priorytet sprawy.
    #[serde(rename = "priorytet")]
    priority: Priority,
    /// Krótkie streszczenie reklamacji; dane osobowe wyłącznie w postaci tokenów.
    #[serde(rename = "streszczenie")]
    summary: String,
}

#[derive(Default)]
struct ToolsState {
    received_pesels: Vec<String>,
    cases: Vec<Case>,
}

pub struct Tools {
    session: String,
    vault: Arc<Vault>,
    crm: Arc<Crm>,
    journal: Arc<Journal>,
    tokenize_result: bool,
    case_counter: Option<Arc<AtomicUsize>>,
    state: Mutex<ToolsState>,
}

impl Tools {
    pub fn new(
        session: impl Into<String>,
        vault: Arc<Vault>,
        crm: Arc<Crm>,
        journal: Arc<Journal>,
        tokenize_result: bool,
    ) -> Self {
        Self {
            session: session.into(),
            vault,
            crm,
            journal,
            tokenize_result,
            case_counter: None,
            state: Mutex::default(),
        }
    }

    /// Numeruje sprawy wspólnym licznikiem (jeden system reklamacji dla wielu sesji).
    pub fn with_case_counter(mut self, counter: Arc<AtomicUsize>) -> Self {
        self.case_counter = Some(counter);
        self
    }

    fn state(&self) -> std::sync::MutexGuard<'_, ToolsState> {
        self.state
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
    }

    /// Prawdziwe numery PESEL, które narzędzie otrzymało po rozwiązaniu tokenów (audyt po stronie hosta).
    pub fn received_pesels(&self) -> Vec<String> {
        self.state().received_pesels.clone()
    }

    pub fn cases(&self) -> Vec<Case> {
        self.state().cases.clone()
    }

    pub fn customer_by_pesel(&self, argument: &str) -> Value {
        let Some(pesel) = self.vault.resolve(argument.trim()) else {
            return json!({ "blad": "argument pesel musi być tokenem z treści reklamacji" });
        };
        self.state().received_pesels.push(pesel.clone());
        let Some(entry) = self.crm.find(&pesel) else {
            return json!({ "blad": "nie znaleziono klienta w CRM" });
        };
        let result = json!({
            "klientId": entry.customer_id,
            "produkty": entry.products,
            "notatka": entry.note,
        });
        if !self.tokenize_result {
            return result;
        }
        let (result, replaced) = self.vault.tokenize_json(&result);
        if !replaced.is_empty() {
            self.journal.record(
                Layer::Tool,
                Some(&self.session),
                format!(
                    "narzędzie {TOOL_CUSTOMER} zamaskowało w wyniku: {}",
                    describe(&replaced)
                ),
            );
        }
        result
    }

    pub fn create_case(&self, category: Category, priority: Priority, summary: &str) -> Value {
        let safe = self.vault.tokenize(summary);
        if !safe.replaced.is_empty() {
            self.journal.record(
                Layer::Tool,
                Some(&self.session),
                format!(
                    "narzędzie {TOOL_CASE} zamaskowało w streszczeniu: {}",
                    describe(&safe.replaced)
                ),
            );
        }
        let mut state = self.state();
        let next = match &self.case_counter {
            Some(counter) => counter.fetch_add(1, Ordering::SeqCst) + 1,
            None => state.cases.len() + 1,
        };
        let number = format!("S-{next:04}");
        state.cases.push(Case {
            number: number.clone(),
            category,
            priority,
            summary: safe.text,
        });
        json!({ "numerSprawy": number })
    }

    pub fn definitions(self: &Arc<Self>) -> Vec<Tool> {
        let customer = Arc::clone(self);
        let case = Arc::clone(self);
        vec![
            define_tool(
                TOOL_CUSTOMER,
                "Zwraca dane klienta z CRM (klientId, produkty, notatka) dla tokenu PESEL z treści reklamacji.",
                move |_invocation, params: CustomerParams| {
                    let tools = Arc::clone(&customer);
                    async move {
                        Ok(ToolResult::Text(
                            tools.customer_by_pesel(&params.pesel).to_string(),
                        ))
                    }
                },
            ),
            define_tool(
                TOOL_CASE,
                "Zakłada sprawę w systemie reklamacji i zwraca numerSprawy.",
                move |_invocation, params: CaseParams| {
                    let tools = Arc::clone(&case);
                    async move {
                        Ok(ToolResult::Text(
                            tools
                                .create_case(params.category, params.priority, &params.summary)
                                .to_string(),
                        ))
                    }
                },
            ),
        ]
    }
}

/// Hook po narzędziu: drugie zabezpieczenie, gdyby narzędzie zwróciło dane osobowe bez tokenizacji.
pub struct TokenizationHook {
    vault: Arc<Vault>,
    journal: Arc<Journal>,
}

impl TokenizationHook {
    pub fn new(vault: Arc<Vault>, journal: Arc<Journal>) -> Self {
        Self { vault, journal }
    }
}

#[async_trait]
impl SessionHooks for TokenizationHook {
    async fn on_post_tool_use(
        &self,
        input: PostToolUseInput,
        context: HookContext,
    ) -> Option<PostToolUseOutput> {
        let (result, replaced) = self.vault.tokenize_json(&input.tool_result);
        if replaced.is_empty() {
            return None;
        }
        self.journal.record(
            Layer::Hook,
            Some(context.session_id.as_str()),
            format!(
                "hook po narzędziu {} zamaskował w wyniku: {}",
                input.tool_name,
                describe(&replaced)
            ),
        );
        Some(PostToolUseOutput {
            modified_result: Some(result),
            ..Default::default()
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use copilot_sdk::types::SessionId;

    const JAN_PESEL: &str = "50412300014";

    fn test_crm() -> Arc<Crm> {
        let path = Path::new(env!("CARGO_MANIFEST_DIR")).join("../../dane/reklamacje/crm.json");
        Arc::new(Crm::load(&path).expect("CRM testowy"))
    }

    fn tools(tokenize_result: bool) -> (Arc<Tools>, Arc<Vault>, Arc<Journal>) {
        let vault = Arc::new(Vault::new());
        let journal = Arc::new(Journal::new());
        let tools = Arc::new(Tools::new(
            "sesja-testowa",
            Arc::clone(&vault),
            test_crm(),
            Arc::clone(&journal),
            tokenize_result,
        ));
        (tools, vault, journal)
    }

    #[test]
    fn test_crm_contains_customers_with_valid_pesel() {
        let crm = test_crm();
        assert_eq!(
            crm.find(JAN_PESEL).map(|e| e.customer_id.as_str()),
            Some("K-1001")
        );
        assert_eq!(
            crm.find("87470400251").map(|e| e.customer_id.as_str()),
            Some("K-1002")
        );
        assert!(crm.find("00000000000").is_none());
    }

    #[test]
    fn customer_by_pesel_gets_real_pesel_after_resolving_token() {
        let (tools, vault, _) = tools(true);
        let token = vault.tokenize(JAN_PESEL).text;
        assert_eq!(token, "‹PESEL_1›");

        let result = tools.customer_by_pesel(&token);

        assert_eq!(tools.received_pesels(), vec![JAN_PESEL.to_owned()]);
        assert_eq!(result["klientId"], "K-1001");
        assert_eq!(result["produkty"].as_array().map(Vec::len), Some(3));
    }

    #[test]
    fn tool_result_is_tokenized_and_contains_no_raw_pesel() {
        let (tools, vault, journal) = tools(true);
        let token = vault.tokenize(JAN_PESEL).text;

        let result = tools.customer_by_pesel(&token).to_string();

        assert!(!result.contains(JAN_PESEL), "{result}");
        assert!(result.contains("PESEL ‹PESEL_1›"), "{result}");
        assert_eq!(journal.from_layer(Layer::Tool).len(), 1);
    }

    #[test]
    fn without_result_tokenization_tool_returns_raw_note() {
        let (tools, vault, journal) = tools(false);
        let token = vault.tokenize(JAN_PESEL).text;

        let result = tools.customer_by_pesel(&token).to_string();

        assert!(result.contains(JAN_PESEL), "{result}");
        assert!(journal.events().is_empty());
    }

    #[test]
    fn raw_pesel_and_unknown_token_are_rejected() {
        let (tools, _, _) = tools(true);

        for argument in [JAN_PESEL, "‹PESEL_7›", ""] {
            let result = tools.customer_by_pesel(argument);
            assert!(result.get("blad").is_some(), "{argument}: {result}");
        }
        assert!(tools.received_pesels().is_empty());
    }

    #[test]
    fn shared_counter_numbers_cases_across_sessions() {
        let counter = Arc::new(AtomicUsize::new(0));
        let new_tools = || {
            Tools::new(
                "s",
                Arc::new(Vault::new()),
                test_crm(),
                Arc::new(Journal::new()),
                true,
            )
            .with_case_counter(Arc::clone(&counter))
        };
        let (a, b) = (new_tools(), new_tools());

        let first = a.create_case(Category::Other, Priority::Normal, "x");
        let second = b.create_case(Category::Other, Priority::Normal, "y");

        assert_eq!(first["numerSprawy"], "S-0001");
        assert_eq!(second["numerSprawy"], "S-0002");
    }

    #[test]
    fn create_case_stores_tokenized_version_and_numbers_cases() {
        let (tools, vault, journal) = tools(true);
        let token = vault.tokenize(JAN_PESEL).text;

        let first = tools.create_case(
            Category::Transfer,
            Priority::High,
            &format!("Klient {token} zgłasza błędny przelew"),
        );
        let second = tools.create_case(
            Category::Card,
            Priority::Normal,
            &format!("Model przepisał PESEL {JAN_PESEL}"),
        );

        assert_eq!(first["numerSprawy"], "S-0001");
        assert_eq!(second["numerSprawy"], "S-0002");
        let cases = tools.cases();
        assert_eq!(cases[0].summary, "Klient ‹PESEL_1› zgłasza błędny przelew");
        assert_eq!(cases[1].summary, "Model przepisał PESEL ‹PESEL_1›");
        assert_eq!(journal.from_layer(Layer::Tool).len(), 1);
    }

    #[test]
    fn definitions_expose_both_tools_with_schema() {
        let (tools, _, _) = tools(true);
        let definitions = tools.definitions();
        let names: Vec<&str> = definitions.iter().map(|t| t.name.as_str()).collect();
        assert_eq!(names, vec![TOOL_CUSTOMER, TOOL_CASE]);
        let schema = serde_json::to_string(&definitions[1].parameters).expect("schemat");
        assert!(
            schema.contains("kategoria") && schema.contains("priorytet"),
            "{schema}"
        );
    }

    fn hook_input(result: Value) -> PostToolUseInput {
        serde_json::from_value(json!({
            "sessionId": "sesja-testowa",
            "timestamp": 1.0,
            "cwd": ".",
            "toolName": TOOL_CUSTOMER,
            "toolArgs": {},
            "toolResult": result,
        }))
        .expect("wejście hooka")
    }

    #[tokio::test]
    async fn hook_tokenizes_tool_result_containing_raw_pesel() {
        let (_, vault, journal) = tools(true);
        let hook = TokenizationHook::new(vault, Arc::clone(&journal));
        let result = json!({
            "resultType": "success",
            "textResultForLlm": format!("{{\"notatka\":\"PESEL {JAN_PESEL}\"}}"),
        });

        let output = hook
            .on_post_tool_use(
                hook_input(result),
                HookContext {
                    session_id: SessionId::new("sesja-testowa"),
                },
            )
            .await
            .expect("hook powinien podmienić wynik");

        let modified = output
            .modified_result
            .expect("zmodyfikowany wynik")
            .to_string();
        assert!(!modified.contains(JAN_PESEL), "{modified}");
        assert!(modified.contains("‹PESEL_1›"), "{modified}");
        assert_eq!(journal.from_layer(Layer::Hook).len(), 1);
    }

    #[tokio::test]
    async fn hook_does_not_change_result_without_personal_data() {
        let (_, vault, journal) = tools(true);
        let hook = TokenizationHook::new(vault, Arc::clone(&journal));
        let output = hook
            .on_post_tool_use(
                hook_input(json!({"resultType": "success", "textResultForLlm": "S-0001"})),
                HookContext {
                    session_id: SessionId::new("sesja-testowa"),
                },
            )
            .await;
        assert!(output.is_none());
        assert!(journal.events().is_empty());
    }
}
