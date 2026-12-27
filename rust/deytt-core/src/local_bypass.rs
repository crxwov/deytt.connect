use serde::{Deserialize, Serialize};

pub const ROUTE_ID: &str = "local:zapret";
pub const DEFAULT_STRATEGY: &str = "ALT11";

pub const RESOURCES: &[(&str, &str)] = &[
    ("youtube", "https://www.youtube.com/"),
    ("youtube video redirect", "https://redirector.googlevideo.com/"),
    ("discord", "https://discord.com/"),
    ("discord gateway", "https://gateway.discord.gg/"),
    ("discord cdn", "https://cdn.discordapp.com/"),
    ("discord updates", "https://updates.discord.com/"),
    ("youtube short", "https://youtu.be/"),
    ("youtube image", "https://i.ytimg.com/"),
    ("google", "https://www.google.com/"),
    ("gstatic", "https://www.gstatic.com/"),
    ("cloudflare", "https://www.cloudflare.com/"),
    ("cloudflare cdn", "https://cdnjs.cloudflare.com/"),
    ("cloudflare dns 1", "ping:1.1.1.1"),
    ("cloudflare dns 2", "ping:1.0.0.1"),
    ("google dns 1", "ping:8.8.8.8"),
    ("google dns 2", "ping:8.8.4.4"),
];

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct LocalResourceResult {
    pub name: String,
    pub available: bool,
    pub milliseconds: Option<i64>,
    pub error: Option<String>,
    #[serde(default)]
    pub http_status: Option<i32>,
    #[serde(default)]
    pub http: Option<String>,
    #[serde(default)]
    pub tls12: Option<String>,
    #[serde(default)]
    pub tls13: Option<String>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct LocalStrategyResult {
    pub strategy: String,
    pub state: String,
    pub resources: Vec<LocalResourceResult>,
}

impl LocalStrategyResult {
    pub fn successes(&self) -> usize {
        self.resources.iter().filter(|r| r.available).count()
    }

    pub fn http_responses(&self) -> usize {
        self.resources
            .iter()
            .filter(|r| r.http_status.is_some())
            .count()
    }

    pub fn primary_successes(&self) -> usize {
        self.resources
            .iter()
            .filter(|r| r.available && (r.name == "youtube" || r.name == "discord"))
            .count()
    }

    pub fn service_successes(&self) -> usize {
        self.resources
            .iter()
            .filter(|r| {
                r.available && (r.name.starts_with("youtube") || r.name.starts_with("discord"))
            })
            .count()
    }

    pub fn response_time(&self) -> i64 {
        let mut sum: f64 = 0.0;
        let mut count: usize = 0;
        for r in &self.resources {
            if r.available {
                sum += r.milliseconds.unwrap_or(0) as f64;
                count += 1;
            }
        }
        if count == 0 {
            0
        } else {
            // .NET Math.Round uses banker's rounding (ties to even).
            (sum / count as f64).round_ties_even() as i64
        }
    }
}

/// Picks the best completed Zapret strategy using exact tie-breaking rules from `LocalBypass.cs`.
pub fn recommend_strategy(results: &[LocalStrategyResult], current: &str) -> Option<String> {
    results
        .iter()
        .filter(|r| r.state == "complete" && r.primary_successes() > 0)
        .max_by(|a, b| {
            a.primary_successes()
                .cmp(&b.primary_successes())
                .then_with(|| a.service_successes().cmp(&b.service_successes()))
                .then_with(|| a.successes().cmp(&b.successes()))
                // Lower response time is better, so reverse comparison for max_by.
                .then_with(|| b.response_time().cmp(&a.response_time()))
                .then_with(|| (a.strategy == current).cmp(&(b.strategy == current)))
        })
        .map(|r| r.strategy.clone())
}
