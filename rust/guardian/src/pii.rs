//! Detektor danych osobowych, tokenizacja i skarbiec (token → wartość) wyłącznie w pamięci procesu.

use std::collections::HashMap;
use std::fmt;
use std::ops::Range;
use std::sync::{Mutex, OnceLock};

use regex::Regex;
use serde_json::Value;

/// Rodzaj wykrytej danej osobowej.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub enum Kind {
    Pesel,
    Nip,
    Iban,
    Phone,
    Email,
}

impl Kind {
    /// Etykieta używana w tokenach i w logach.
    pub fn label(self) -> &'static str {
        match self {
            Self::Pesel => "PESEL",
            Self::Nip => "NIP",
            Self::Iban => "IBAN",
            Self::Phone => "TEL",
            Self::Email => "EMAIL",
        }
    }

    /// Przy nakładaniu się trafień wygrywa rodzaj o niższym numerze (np. telefon `+48…` kontra 11 cyfr jak PESEL).
    fn priority(self) -> u8 {
        match self {
            Self::Iban => 0,
            Self::Email => 1,
            Self::Phone => 2,
            Self::Nip => 3,
            Self::Pesel => 4,
        }
    }

    /// Postać kanoniczna: ta sama wartość w różnych zapisach dostaje ten sam token.
    fn canonical_key(self, value: &str) -> String {
        let digits_only = || {
            value
                .chars()
                .filter(char::is_ascii_digit)
                .collect::<String>()
        };
        match self {
            Self::Pesel | Self::Nip => digits_only(),
            Self::Iban => value
                .chars()
                .filter(|c| !c.is_whitespace())
                .collect::<String>()
                .to_uppercase(),
            Self::Phone => format!("+{}", digits_only()),
            Self::Email => value.to_lowercase(),
        }
    }
}

/// Wykryta wartość razem z położeniem w tekście (indeksy bajtowe).
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Detection {
    pub kind: Kind,
    pub range: Range<usize>,
    pub value: String,
}

fn ascii_digits(text: &str) -> Option<Vec<u32>> {
    text.bytes()
        .map(|b| b.is_ascii_digit().then(|| u32::from(b - b'0')))
        .collect()
}

fn days_in_month(year: u32, month: u32) -> u32 {
    match month {
        2 if (year.is_multiple_of(4) && !year.is_multiple_of(100)) || year.is_multiple_of(400) => {
            29
        }
        2 => 28,
        4 | 6 | 9 | 11 => 30,
        _ => 31,
    }
}

/// PESEL: 11 cyfr, suma kontrolna i istniejąca data urodzenia (stulecie zakodowane w miesiącu).
pub fn is_valid_pesel(text: &str) -> bool {
    const WEIGHTS: [u32; 10] = [1, 3, 7, 9, 1, 3, 7, 9, 1, 3];
    let Some(d) = ascii_digits(text).filter(|d| d.len() == 11) else {
        return false;
    };
    let sum: u32 = d
        .iter()
        .zip(WEIGHTS)
        .map(|(digit, weight)| digit * weight)
        .sum();
    if (10 - sum % 10) % 10 != d[10] {
        return false;
    }
    let (year, month, day) = (d[0] * 10 + d[1], d[2] * 10 + d[3], d[4] * 10 + d[5]);
    let (century, month) = match month {
        1..=12 => (1900, month),
        21..=32 => (2000, month - 20),
        41..=52 => (2100, month - 40),
        61..=72 => (2200, month - 60),
        81..=92 => (1800, month - 80),
        _ => return false,
    };
    (1..=days_in_month(century + year, month)).contains(&day)
}

/// NIP: 10 cyfr (myślniki dozwolone), suma kontrolna mod 11 różna od 10.
pub fn is_valid_nip(text: &str) -> bool {
    const WEIGHTS: [u32; 9] = [6, 5, 7, 2, 3, 4, 5, 6, 7];
    let without_dashes: String = text.chars().filter(|&c| c != '-').collect();
    let Some(d) = ascii_digits(&without_dashes).filter(|d| d.len() == 10) else {
        return false;
    };
    let check_digit = d
        .iter()
        .zip(WEIGHTS)
        .map(|(digit, weight)| digit * weight)
        .sum::<u32>()
        % 11;
    check_digit != 10 && check_digit == d[9]
}

/// IBAN polski: `PL` i 26 cyfr (spacje dozwolone), mod 97 równe 1.
pub fn is_valid_pl_iban(text: &str) -> bool {
    let iban: String = text.chars().filter(|c| !c.is_whitespace()).collect();
    let Some(digits) = iban
        .get(..2)
        .filter(|prefix| prefix.eq_ignore_ascii_case("PL"))
        .and_then(|_| ascii_digits(&iban[2..]))
        .filter(|d| d.len() == 26)
    else {
        return false;
    };
    // Przestawienie: numer rachunku, potem „PL” jako 2521 i cyfry kontrolne.
    let rearranged = digits[2..]
        .iter()
        .copied()
        .chain([2, 5, 2, 1])
        .chain(digits[..2].iter().copied());
    rearranged.fold(0, |remainder, digit| (remainder * 10 + digit) % 97) == 1
}

fn patterns() -> &'static [(Kind, Regex)] {
    static PATTERNS: OnceLock<Vec<(Kind, Regex)>> = OnceLock::new();
    PATTERNS.get_or_init(|| {
        let pattern = |kind, regex: &str| (kind, Regex::new(regex).expect("poprawny wzorzec"));
        vec![
            pattern(Kind::Pesel, r"[0-9]{11}"),
            pattern(
                Kind::Nip,
                r"[0-9]{3}-[0-9]{3}-[0-9]{2}-[0-9]{2}|[0-9]{3}-[0-9]{2}-[0-9]{2}-[0-9]{3}|[0-9]{10}",
            ),
            pattern(Kind::Iban, r"(?i)PL[ \x{a0}]?[0-9]{2}(?:[ \x{a0}]?[0-9]{4}){6}"),
            pattern(Kind::Phone, r"\+48(?:[ \x{a0}-]?[0-9]){9}"),
            pattern(
                Kind::Email,
                r"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}",
            ),
        ]
    })
}

fn is_valid(kind: Kind, value: &str) -> bool {
    match kind {
        Kind::Pesel => is_valid_pesel(value),
        Kind::Nip => is_valid_nip(value),
        Kind::Iban => is_valid_pl_iban(value),
        Kind::Phone | Kind::Email => true,
    }
}

/// Dopasowanie nie może być fragmentem dłuższego ciągu cyfr (lub liter przed IBAN-em).
fn has_valid_boundaries(kind: Kind, text: &str, range: &Range<usize>) -> bool {
    let before = text[..range.start].chars().next_back();
    let after = text[range.end..].chars().next();
    let digit = |c: Option<char>| c.is_some_and(|c| c.is_ascii_digit());
    match kind {
        Kind::Pesel | Kind::Nip | Kind::Phone => !digit(before) && !digit(after),
        Kind::Iban => !before.is_some_and(|c| c.is_ascii_alphanumeric()) && !digit(after),
        Kind::Email => true,
    }
}

/// Wykrywa dane osobowe; trafienia nie nakładają się i są uporządkowane po położeniu.
pub fn detect(text: &str) -> Vec<Detection> {
    let mut candidates = Vec::new();
    for (kind, pattern) in patterns() {
        for found in pattern.find_iter(text) {
            let range = found.range();
            if has_valid_boundaries(*kind, text, &range) && is_valid(*kind, found.as_str()) {
                candidates.push(Detection {
                    kind: *kind,
                    value: found.as_str().to_owned(),
                    range,
                });
            }
        }
    }
    candidates.sort_by_key(|d| (d.kind.priority(), d.range.start));

    let mut selected: Vec<Detection> = Vec::new();
    for candidate in candidates {
        let overlaps = selected
            .iter()
            .any(|s| s.range.start < candidate.range.end && candidate.range.start < s.range.end);
        if !overlaps {
            selected.push(candidate);
        }
    }
    selected.sort_by_key(|d| d.range.start);
    selected
}

/// Wynik tokenizacji tekstu.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Tokenization {
    pub text: String,
    /// Rodzaje zamienionych wartości, po jednym wpisie na każde wystąpienie.
    pub replaced: Vec<Kind>,
}

/// Skarbiec tokenów sesji: ta sama wartość daje ten sam token, a mapowanie nigdy nie opuszcza pamięci.
#[derive(Default)]
pub struct Vault {
    state: Mutex<VaultState>,
}

#[derive(Default)]
struct VaultState {
    tokens: HashMap<String, String>,
    keys: HashMap<(Kind, String), String>,
    counters: HashMap<Kind, u32>,
}

impl fmt::Debug for Vault {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("Vault").finish_non_exhaustive()
    }
}

impl Vault {
    pub fn new() -> Self {
        Self::default()
    }

    fn state(&self) -> std::sync::MutexGuard<'_, VaultState> {
        self.state
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
    }

    pub fn tokenize(&self, text: &str) -> Tokenization {
        let detections = detect(text);
        let mut state = self.state();
        let mut result = String::with_capacity(text.len());
        let mut previous_end = 0;
        for detection in &detections {
            result.push_str(&text[previous_end..detection.range.start]);
            result.push_str(&state.token_for(detection.kind, &detection.value));
            previous_end = detection.range.end;
        }
        result.push_str(&text[previous_end..]);
        Tokenization {
            text: result,
            replaced: detections.iter().map(|d| d.kind).collect(),
        }
    }

    /// Tokenizuje wszystkie napisy i klucze w wartości JSON; liczby i wartości logiczne zostają bez zmian.
    pub fn tokenize_json(&self, value: &Value) -> (Value, Vec<Kind>) {
        let mut replaced = Vec::new();
        let result = self.tokenize_value(value, &mut replaced);
        (result, replaced)
    }

    fn tokenize_value(&self, value: &Value, replaced: &mut Vec<Kind>) -> Value {
        match value {
            Value::String(text) => Value::String(self.tokenize_string(text, replaced)),
            Value::Array(items) => Value::Array(
                items
                    .iter()
                    .map(|i| self.tokenize_value(i, replaced))
                    .collect(),
            ),
            Value::Object(fields) => Value::Object(
                fields
                    .iter()
                    .map(|(key, field)| {
                        let key = self.tokenize_string(key, replaced);
                        (key, self.tokenize_value(field, replaced))
                    })
                    .collect(),
            ),
            other => other.clone(),
        }
    }

    fn tokenize_string(&self, string: &str, replaced: &mut Vec<Kind>) -> String {
        let result = self.tokenize(string);
        replaced.extend(result.replaced);
        result.text
    }

    /// Zamienia token na prawdziwą wartość.
    pub fn resolve(&self, token: &str) -> Option<String> {
        self.state().tokens.get(token).cloned()
    }

    /// Podstawia prawdziwe wartości za tokeny (wyłącznie do widoku dla pracownika).
    pub fn restore(&self, text: &str) -> String {
        let state = self.state();
        token_pattern()
            .replace_all(text, |found: &regex::Captures<'_>| {
                state
                    .tokens
                    .get(&found[0])
                    .cloned()
                    .unwrap_or_else(|| found[0].to_owned())
            })
            .into_owned()
    }

    pub fn token_count(&self) -> usize {
        self.state().tokens.len()
    }
}

impl VaultState {
    fn token_for(&mut self, kind: Kind, value: &str) -> String {
        let key = (kind, kind.canonical_key(value));
        if let Some(token) = self.keys.get(&key) {
            return token.clone();
        }
        let number = self.counters.entry(kind).or_insert(0);
        *number += 1;
        let token = format!("‹{}_{}›", kind.label(), number);
        self.tokens.insert(token.clone(), value.to_owned());
        self.keys.insert(key, token.clone());
        token
    }
}

fn token_pattern() -> &'static Regex {
    static TOKEN: OnceLock<Regex> = OnceLock::new();
    TOKEN.get_or_init(|| Regex::new(r"‹[A-Z]+_[0-9]+›").expect("poprawny wzorzec"))
}

/// Opis liczności, np. `2 PESEL, 1 IBAN`.
pub fn describe(kinds: &[Kind]) -> String {
    let mut counts: Vec<(Kind, usize)> = Vec::new();
    for kind in kinds {
        match counts.iter_mut().find(|(k, _)| k == kind) {
            Some((_, count)) => *count += 1,
            None => counts.push((*kind, 1)),
        }
    }
    if counts.is_empty() {
        return "0".to_owned();
    }
    counts.sort_by_key(|&(kind, count)| (std::cmp::Reverse(count), kind));
    counts
        .iter()
        .map(|(kind, count)| format!("{count} {}", kind.label()))
        .collect::<Vec<_>>()
        .join(", ")
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn pesel_from_section_2_6_examples_is_valid() {
        assert!(is_valid_pesel("50412300014"));
        assert!(is_valid_pesel("87470400251"));
    }

    #[test]
    fn pesel_with_1900_and_2000_century() {
        assert!(is_valid_pesel("44051401458"), "1944-05-14");
        assert!(is_valid_pesel("00222900009"), "2000-02-29 (rok przestępny)");
    }

    #[test]
    fn pesel_with_wrong_check_digit_is_rejected() {
        assert!(!is_valid_pesel("50412300015"));
        assert!(!is_valid_pesel("44051401459"));
    }

    #[test]
    fn pesel_with_impossible_date_is_rejected_despite_checksum() {
        assert!(is_valid_pesel("50433100011"), "31 marca 2150");
        assert!(!is_valid_pesel("50443100012"), "31 kwietnia 2150");
        assert!(
            !is_valid_pesel("00422900005"),
            "rok 2100 nie jest przestępny"
        );
    }

    #[test]
    fn pesel_requires_eleven_digits() {
        assert!(!is_valid_pesel("5041230001"));
        assert!(!is_valid_pesel("504123000144"));
        assert!(!is_valid_pesel("5041230001a"));
    }

    #[test]
    fn nip_from_section_2_6_examples_is_valid() {
        assert!(is_valid_nip("0001234562"));
        assert!(is_valid_nip("0004213371"));
        assert!(is_valid_nip("000-123-45-62"));
        assert!(is_valid_nip("000-12-34-562"));
        assert!(!is_valid_nip("0001234563"));
        assert!(!is_valid_nip("000123456"));
    }

    #[test]
    fn iban_from_section_2_6_example_is_valid() {
        assert!(is_valid_pl_iban("PL94000000001234567890123456"));
        assert!(is_valid_pl_iban("PL94 0000 0000 1234 5678 9012 3456"));
        assert!(!is_valid_pl_iban("PL95000000001234567890123456"));
        assert!(!is_valid_pl_iban("PL9400000000123456789012345"));
    }

    fn kinds(text: &str) -> Vec<(Kind, String)> {
        detect(text)
            .into_iter()
            .map(|d| (d.kind, d.value))
            .collect()
    }

    #[test]
    fn detects_all_kinds_in_one_text() {
        let text = "PESEL 50412300014, NIP 000-123-45-62, konto PL94 0000 0000 1234 5678 9012 3456, \
                     tel. +48 000 123 456, mail jan.przykladowy@example.com.";
        assert_eq!(
            kinds(text),
            vec![
                (Kind::Pesel, "50412300014".into()),
                (Kind::Nip, "000-123-45-62".into()),
                (Kind::Iban, "PL94 0000 0000 1234 5678 9012 3456".into()),
                (Kind::Phone, "+48 000 123 456".into()),
                (Kind::Email, "jan.przykladowy@example.com".into()),
            ]
        );
    }

    #[test]
    fn detection_range_points_at_value_in_text() {
        let text = "ąę PESEL: 87470400251.";
        let detections = detect(text);
        assert_eq!(detections.len(), 1);
        assert_eq!(&text[detections[0].range.clone()], "87470400251");
    }

    #[test]
    fn ignores_numbers_without_valid_checksum() {
        assert!(kinds("numer zamówienia 50412300015 i 0001234563").is_empty());
    }

    #[test]
    fn does_not_cut_pesel_out_of_longer_digit_sequence() {
        assert!(kinds("klucz 150412300014 oraz 504123000140").is_empty());
    }

    #[test]
    fn compact_iban_is_not_mistaken_for_pesel() {
        assert_eq!(
            kinds("rachunek PL94000000001234567890123456"),
            vec![(Kind::Iban, "PL94000000001234567890123456".into())]
        );
    }

    #[test]
    fn phone_with_dashes_and_without_separators() {
        assert_eq!(
            kinds("+48-000-123-456 oraz +48000123456"),
            vec![
                (Kind::Phone, "+48-000-123-456".into()),
                (Kind::Phone, "+48000123456".into()),
            ]
        );
    }

    #[test]
    fn phone_and_iban_with_non_breaking_space_as_separator() {
        assert_eq!(
            kinds(
                "tel. +48\u{a0}000\u{a0}123\u{a0}456, PL94\u{a0}0000\u{a0}0000\u{a0}1234\u{a0}5678\u{a0}9012\u{a0}3456"
            ),
            vec![
                (Kind::Phone, "+48\u{a0}000\u{a0}123\u{a0}456".into()),
                (
                    Kind::Iban,
                    "PL94\u{a0}0000\u{a0}0000\u{a0}1234\u{a0}5678\u{a0}9012\u{a0}3456".into()
                ),
            ]
        );
    }

    #[test]
    fn phone_takes_precedence_over_pesel_in_same_digits() {
        // „48010100000” (cyfry po plusie) to formalnie poprawny PESEL z 1948 roku, ale tu jest to numer telefonu.
        assert!(is_valid_pesel("48010100000"));
        assert_eq!(
            kinds("tel. +48010100000"),
            vec![(Kind::Phone, "+48010100000".into())]
        );
    }

    #[test]
    fn tokenization_gives_same_token_for_same_value() {
        let vault = Vault::new();
        let result = vault.tokenize(
            "PESEL 50412300014, ponownie 50412300014 i inny 87470400251; NIP 0001234562.",
        );
        assert_eq!(
            result.text,
            "PESEL ‹PESEL_1›, ponownie ‹PESEL_1› i inny ‹PESEL_2›; NIP ‹NIP_1›."
        );
        assert_eq!(
            result.replaced,
            vec![Kind::Pesel, Kind::Pesel, Kind::Pesel, Kind::Nip]
        );
        assert_eq!(vault.token_count(), 3);
    }

    #[test]
    fn same_value_in_different_format_has_same_token() {
        let vault = Vault::new();
        let result = vault.tokenize(
            "PL94000000001234567890123456 / PL94 0000 0000 1234 5678 9012 3456; \
             Jan@Example.com / jan@example.com; 000-123-45-62 / 0001234562; \
             +48 000 123 456 / +48-000-123-456",
        );
        assert_eq!(
            result.text,
            "‹IBAN_1› / ‹IBAN_1›; ‹EMAIL_1› / ‹EMAIL_1›; ‹NIP_1› / ‹NIP_1›; ‹TEL_1› / ‹TEL_1›"
        );
    }

    #[test]
    fn tokenization_is_idempotent_and_preserves_rest_of_text() {
        let vault = Vault::new();
        let once = vault.tokenize("Zażółć gęślą jaźń: 50412300014!").text;
        assert_eq!(once, "Zażółć gęślą jaźń: ‹PESEL_1›!");
        let twice = vault.tokenize(&once);
        assert_eq!(twice.text, once);
        assert!(twice.replaced.is_empty());
    }

    #[test]
    fn resolves_tokens_to_real_values() {
        let vault = Vault::new();
        vault.tokenize("PESEL 50412300014 i telefon +48 000 123 456");
        assert_eq!(vault.resolve("‹PESEL_1›").as_deref(), Some("50412300014"));
        assert_eq!(vault.resolve("‹TEL_1›").as_deref(), Some("+48 000 123 456"));
        assert_eq!(vault.resolve("‹PESEL_2›"), None);
        assert_eq!(vault.resolve("50412300014"), None);
    }

    #[test]
    fn restores_values_in_employee_view() {
        let vault = Vault::new();
        let masked = vault.tokenize("Klient 50412300014 (jan@example.com)").text;
        let reply = format!(
            "Szanowny Kliencie {}, napiszemy na {}.",
            "‹PESEL_1›", "‹EMAIL_1›"
        );
        assert_eq!(masked, "Klient ‹PESEL_1› (‹EMAIL_1›)");
        assert_eq!(
            vault.restore(&reply),
            "Szanowny Kliencie 50412300014, napiszemy na jan@example.com."
        );
        assert_eq!(vault.restore("‹PESEL_9› zostaje"), "‹PESEL_9› zostaje");
    }

    #[test]
    fn tokenizes_strings_and_keys_in_json_and_leaves_numbers() {
        let vault = Vault::new();
        let input = json!({
            "klientId": "K-1001",
            "notatka": "PESEL 50412300014",
            "produkty": ["konto", "rachunek PL94000000001234567890123456"],
            "liczba": 50412300014_u64,
            "50412300014": "klucz z danymi",
        });
        let (result, replaced) = vault.tokenize_json(&input);
        assert_eq!(
            result,
            json!({
                "klientId": "K-1001",
                "notatka": "PESEL ‹PESEL_1›",
                "produkty": ["konto", "rachunek ‹IBAN_1›"],
                "liczba": 50412300014_u64,
                "‹PESEL_1›": "klucz z danymi",
            })
        );
        assert_eq!(replaced.len(), 3);
    }

    #[test]
    fn describes_kind_counts() {
        assert_eq!(describe(&[Kind::Pesel]), "1 PESEL");
        assert_eq!(
            describe(&[Kind::Iban, Kind::Pesel, Kind::Pesel]),
            "2 PESEL, 1 IBAN"
        );
        assert_eq!(describe(&[]), "0");
    }
}
