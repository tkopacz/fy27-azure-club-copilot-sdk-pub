//! Dziennik zdarzeń ochronnych: każda warstwa zapisuje tu, co zamaskowała lub zablokowała.
//! Wpisy trafiają do `tracing` (log dla operatora) i do pamięci (asercje w testach, podsumowanie).

use std::sync::Mutex;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Layer {
    Input,
    Tool,
    Hook,
    Wire,
}

impl Layer {
    pub fn name(self) -> &'static str {
        match self {
            Self::Input => "wejście",
            Self::Tool => "narzędzie",
            Self::Hook => "hook",
            Self::Wire => "drut",
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Event {
    pub layer: Layer,
    pub session: Option<String>,
    pub message: String,
}

#[derive(Debug, Default)]
pub struct Journal {
    events: Mutex<Vec<Event>>,
}

impl Journal {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn record(&self, layer: Layer, session: Option<&str>, message: impl Into<String>) {
        let message = message.into();
        tracing::warn!(warstwa = layer.name(), sesja = session, "{message}");
        self.events
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .push(Event {
                layer,
                session: session.map(str::to_owned),
                message,
            });
    }

    pub fn events(&self) -> Vec<Event> {
        self.events
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .clone()
    }

    pub fn from_layer(&self, layer: Layer) -> Vec<Event> {
        self.events()
            .into_iter()
            .filter(|e| e.layer == layer)
            .collect()
    }
}
