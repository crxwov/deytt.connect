use std::collections::BTreeMap;

use serde::{Deserialize, Serialize};

pub const MAX_VALID_LATENCY_MILLIS: i64 = 8_000;

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct RouteProbeSample {
    pub route_id: String,
    pub latency_millis: Option<i64>,
    pub download_bytes_per_second: Option<i64>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize, Serialize)]
#[serde(rename_all = "UPPERCASE")]
pub enum RouteGrade {
    Good,
    Medium,
    Poor,
    Unrated,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct RouteLatencySummary {
    pub best_millis: i64,
    pub average_millis: i64,
    pub worst_millis: i64,
}

pub fn is_valid_latency_millis(sample: i64) -> bool {
    (0..=MAX_VALID_LATENCY_MILLIS).contains(&sample)
}

pub fn median_latency_millis(samples: &[i64]) -> Option<i64> {
    let mut sorted: Vec<i64> = samples
        .iter()
        .copied()
        .filter(|&v| is_valid_latency_millis(v))
        .collect();
    if sorted.is_empty() {
        return None;
    }
    sorted.sort_unstable();
    let mid = sorted.len() / 2;
    if sorted.len() % 2 == 1 {
        Some(sorted[mid])
    } else {
        Some(sorted[mid - 1] + (sorted[mid] - sorted[mid - 1]) / 2)
    }
}

pub fn latency_summary(samples: &[i64]) -> Option<RouteLatencySummary> {
    let valid: Vec<i64> = samples
        .iter()
        .copied()
        .filter(|&v| is_valid_latency_millis(v))
        .collect();
    if valid.is_empty() {
        return None;
    }
    let best_millis = *valid.iter().min().unwrap();
    let worst_millis = *valid.iter().max().unwrap();
    let sum: f64 = valid.iter().map(|&v| v as f64).sum();
    let average_millis = (sum / valid.len() as f64).round() as i64;
    Some(RouteLatencySummary {
        best_millis,
        average_millis,
        worst_millis,
    })
}

/// Ranks whichever HTTP latency samples are available while a full scan is still running.
pub fn grade_by_latency(samples: &[RouteProbeSample]) -> BTreeMap<String, RouteGrade> {
    let measured: Vec<&RouteProbeSample> = samples
        .iter()
        .filter(|s| s.latency_millis.map(is_valid_latency_millis).unwrap_or(false))
        .collect();
    if measured.is_empty() {
        return samples
            .iter()
            .map(|s| (s.route_id.clone(), RouteGrade::Unrated))
            .collect();
    }
    let fastest = measured.iter().map(|s| s.latency_millis.unwrap()).min().unwrap();
    let slowest = measured.iter().map(|s| s.latency_millis.unwrap()).max().unwrap();
    let first_id = measured
        .iter()
        .map(|s| s.route_id.as_str())
        .min()
        .unwrap_or("");

    samples
        .iter()
        .map(|sample| {
            let grade = match sample.latency_millis.filter(|&v| is_valid_latency_millis(v)) {
                None => RouteGrade::Unrated,
                Some(latency) if fastest == slowest && latency == fastest => {
                    if sample.route_id == first_id {
                        RouteGrade::Good
                    } else {
                        RouteGrade::Medium
                    }
                }
                Some(latency) if latency == fastest => RouteGrade::Good,
                Some(latency) if latency == slowest => RouteGrade::Poor,
                Some(_) => RouteGrade::Medium,
            };
            (sample.route_id.clone(), grade)
        })
        .collect()
}

/// Compares only complete HTTP latency + download samples from one country scan.
pub fn grade(samples: &[RouteProbeSample]) -> BTreeMap<String, RouteGrade> {
    let complete: Vec<&RouteProbeSample> = samples.iter().filter(is_complete).collect();
    if complete.len() < 2 {
        return samples
            .iter()
            .map(|s| (s.route_id.clone(), RouteGrade::Unrated))
            .collect();
    }
    let ranked = rank(&complete);
    let mut grades = BTreeMap::new();
    let total = ranked.len() as f64;
    for (index, (id, _)) in ranked.into_iter().enumerate() {
        let percentile = index as f64 / total;
        let g = if index == 0 {
            RouteGrade::Good
        } else if percentile >= 2.0 / 3.0 {
            RouteGrade::Poor
        } else {
            RouteGrade::Medium
        };
        grades.insert(id, g);
    }
    for sample in samples {
        grades
            .entry(sample.route_id.clone())
            .or_insert(RouteGrade::Unrated);
    }
    grades
}

pub fn best_route_id(samples: &[RouteProbeSample]) -> Option<String> {
    let complete: Vec<&RouteProbeSample> = samples.iter().filter(is_complete).collect();
    if complete.len() < 2 {
        return None;
    }
    rank(&complete).into_iter().next().map(|(id, _)| id)
}

pub fn worst_route_id(samples: &[RouteProbeSample]) -> Option<String> {
    let complete: Vec<&RouteProbeSample> = samples.iter().filter(is_complete).collect();
    if complete.len() < 2 {
        return None;
    }
    rank(&complete).into_iter().last().map(|(id, _)| id)
}

fn is_complete(sample: &&RouteProbeSample) -> bool {
    sample
        .latency_millis
        .map(is_valid_latency_millis)
        .unwrap_or(false)
        && sample.download_bytes_per_second.unwrap_or(0) > 0
}

fn rank(samples: &[&RouteProbeSample]) -> Vec<(String, f64)> {
    let latencies: Vec<f64> = samples.iter().map(|s| s.latency_millis.unwrap() as f64).collect();
    let speeds: Vec<f64> = samples
        .iter()
        .map(|s| s.download_bytes_per_second.unwrap() as f64)
        .collect();
    let (lat_min, lat_max) = min_max(&latencies);
    let (spd_min, spd_max) = min_max(&speeds);

    let mut scored: Vec<(String, f64)> = samples
        .iter()
        .map(|s| {
            let lat_norm = scale(s.latency_millis.unwrap() as f64, lat_min, lat_max, true);
            let spd_norm = scale(
                s.download_bytes_per_second.unwrap() as f64,
                spd_min,
                spd_max,
                false,
            );
            (s.route_id.clone(), (lat_norm + spd_norm) / 2.0)
        })
        .collect();
    scored.sort_by(|a, b| b.1.total_cmp(&a.1).then_with(|| a.0.cmp(&b.0)));
    scored
}

fn min_max(values: &[f64]) -> (f64, f64) {
    let mut min = f64::INFINITY;
    let mut max = f64::NEG_INFINITY;
    for &v in values {
        if v < min {
            min = v;
        }
        if v > max {
            max = v;
        }
    }
    (min, max)
}

fn scale(value: f64, min: f64, max: f64, lower_is_better: bool) -> f64 {
    if (max - min).abs() < f64::EPSILON {
        return 0.5;
    }
    let normalized = (value - min) / (max - min);
    if lower_is_better {
        1.0 - normalized
    } else {
        normalized
    }
}
