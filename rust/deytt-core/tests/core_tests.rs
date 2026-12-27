use std::collections::BTreeMap;
use std::ffi::{CStr, CString};

use base64::engine::general_purpose::STANDARD;
use base64::Engine;
use serde_json::{json, Value};

use deytt_core::local_bypass::{self, LocalResourceResult, LocalStrategyResult};
use deytt_core::probe_scoring::{self, RouteGrade, RouteProbeSample};
use deytt_core::{cdn_lte, ffi, route_region, xray_route};

#[test]
fn route_region_parses_and_formats_flags() {
    assert!(route_region::is_country_code("DE"));
    assert!(!route_region::is_country_code("de"));
    assert!(!route_region::is_country_code("DEU"));

    let parsed = route_region::parse_tag("route:FI:HYSTERIA2").unwrap();
    assert_eq!(parsed.country, "FI");
    assert_eq!(parsed.protocol, "HYSTERIA2");
    assert!(route_region::parse_tag("route:AUTO:VLESS").is_none());
    assert!(route_region::parse_tag("route:FI:WIREGUARD").is_none());

    assert_eq!(route_region::flag_emoji("DE"), "🇩🇪");
    assert_eq!(route_region::flag_emoji("auto"), "\u{25C9}");
}

#[test]
fn local_bypass_recommends_with_tie_breakers() {
    let mk = |strategy: &str, state: &str, res: Vec<(&str, bool, i64)>| LocalStrategyResult {
        strategy: strategy.to_string(),
        state: state.to_string(),
        resources: res
            .into_iter()
            .map(|(name, ok, ms)| LocalResourceResult {
                name: name.to_string(),
                available: ok,
                milliseconds: Some(ms),
                error: None,
                http_status: if ok { Some(200) } else { None },
                http: None,
                tls12: None,
                tls13: None,
            })
            .collect(),
    };

    let results = vec![
        mk("ALT1", "complete", vec![("youtube", true, 50), ("discord", false, 0)]),
        mk("ALT2", "complete", vec![("youtube", true, 80), ("discord", true, 90)]),
        mk("ALT3", "complete", vec![("youtube", true, 40), ("discord", true, 60)]),
        mk("ALT4", "running", vec![("youtube", true, 1), ("discord", true, 1)]),
    ];
    assert_eq!(
        local_bypass::recommend_strategy(&results, "ALT2").as_deref(),
        Some("ALT3")
    );
}

#[test]
fn probe_scoring_grades_complete_and_latency_samples() {
    let samples = vec![
        RouteProbeSample {
            route_id: "route:FI:VLESS".into(),
            latency_millis: Some(70),
            download_bytes_per_second: Some(10_000_000),
        },
        RouteProbeSample {
            route_id: "route:DE:VLESS".into(),
            latency_millis: Some(140),
            download_bytes_per_second: Some(5_000_000),
        },
        RouteProbeSample {
            route_id: "route:PL:VLESS".into(),
            latency_millis: Some(260),
            download_bytes_per_second: Some(1_000_000),
        },
        RouteProbeSample {
            route_id: "route:IT:VLESS".into(),
            latency_millis: Some(100),
            download_bytes_per_second: None,
        },
    ];
    let grades = probe_scoring::grade(&samples);
    assert_eq!(grades["route:FI:VLESS"], RouteGrade::Good);
    assert_eq!(grades["route:DE:VLESS"], RouteGrade::Medium);
    assert_eq!(grades["route:PL:VLESS"], RouteGrade::Poor);
    assert_eq!(grades["route:IT:VLESS"], RouteGrade::Unrated);
    assert_eq!(
        probe_scoring::best_route_id(&samples).as_deref(),
        Some("route:FI:VLESS")
    );
    assert_eq!(
        probe_scoring::worst_route_id(&samples).as_deref(),
        Some("route:PL:VLESS")
    );
    assert_eq!(probe_scoring::median_latency_millis(&[200, 100, 300]), Some(200));
    assert_eq!(probe_scoring::median_latency_millis(&[100, 200]), Some(150));
}

#[test]
fn cdn_lte_attaches_validates_and_rewrites_port() {
    let profile = json!({
        "outbounds": [{ "type": "urltest", "tag": "автоподбор", "outbounds": [] }],
        "route": { "rules": [] },
        "dns": { "rules": [] }
    })
    .to_string();
    let meta = json!({
        "version": 1,
        "outbound": {
            "tag": "route:DE:LTE",
            "protocol": "vless",
            "settings": {
                "vnext": [{
                    "address": "front.deytt.space",
                    "port": 443,
                    "users": [{
                        "id": "11111111-2222-3333-4444-555555555555",
                        "encryption": "none"
                    }]
                }]
            },
            "streamSettings": {
                "network": "xhttp",
                "security": "tls",
                "tlsSettings": {
                    "serverName": "front.deytt.space",
                    "fingerprint": "chrome",
                    "alpn": ["h2", "http/1.1"]
                },
                "xhttpSettings": {
                    "path": "/cdn/lte-test",
                    "mode": "packet-up",
                    "extra": {
                        "uplinkHTTPMethod": "GET",
                        "uplinkDataPlacement": "header",
                        "uplinkDataKey": "data",
                        "scMaxEachPostBytes": 4096,
                        "scMinPostsIntervalMs": 30,
                        "serverMaxHeaderBytes": 32768,
                        "noSSEHeader": true
                    }
                }
            }
        }
    })
    .to_string();
    let encoded = STANDARD.encode(meta.as_bytes());
    let attached = cdn_lte::attach(&profile, Some(&encoded)).unwrap();
    assert!(cdn_lte::has_valid_metadata(&attached));
    let xray = cdn_lte::build_xray_config(&attached, 10808, Some("188.72.103.5")).unwrap();
    assert!(xray.contains("188.72.103.5"));
    let rewritten =
        cdn_lte::use_socks_port(&attached, 10808, &["188.72.103.5".to_string()]).unwrap();
    let parsed: Value = serde_json::from_str(&rewritten).unwrap();
    assert_eq!(parsed["outbounds"][1]["server_port"], 10808);
    assert_eq!(parsed["route"]["rules"][0]["outbound"], "direct");
}

#[test]
fn xray_route_prepares_runtime_and_excludes_ru_from_auto() {
    let profile = json!({
        "outbounds": [
            { "type": "selector", "tag": "автоподбор", "outbounds": [] },
            { "type": "selector", "tag": "route:DE", "outbounds": [] }
        ],
        "deytt": {
            "xray_routes": {
                "version": 1,
                "routes": {
                    "route:AUTO:VLESS": {
                        "protocol": "vless",
                        "host": "ru.deytt.space",
                        "sni": "ru.deytt.space",
                        "port": 443,
                        "uuid": "11111111-2222-3333-4444-555555555555",
                        "transport": "xhttp",
                        "path": "/xhttp",
                        "mode": "auto",
                        "fingerprint": "chrome",
                        "alpn": ["h2"]
                    },
                    "route:DE:VLESS": {
                        "protocol": "vless",
                        "host": "de.deytt.space",
                        "sni": "de.deytt.space",
                        "port": 443,
                        "uuid": "11111111-2222-3333-4444-555555555555",
                        "transport": "tcp",
                        "fingerprint": "chrome",
                        "alpn": ["h2"]
                    },
                    "route:RU:VLESS": {
                        "protocol": "vless",
                        "host": "ru.deytt.space",
                        "sni": "ru.deytt.space",
                        "port": 443,
                        "uuid": "11111111-2222-3333-4444-555555555555",
                        "transport": "tcp",
                        "fingerprint": "chrome",
                        "alpn": ["h2"]
                    }
                }
            }
        }
    })
    .to_string();

    xray_route::validate(&profile).unwrap();
    let transports = xray_route::describe_transports(&profile).unwrap();
    assert_eq!(transports["route:AUTO:VLESS"], "xhttp");
    assert_eq!(transports["route:DE:VLESS"], "tcp");

    let ips = BTreeMap::from([
        ("ru.deytt.space".to_string(), "1.2.3.4".to_string()),
        ("de.deytt.space".to_string(), "5.6.7.8".to_string()),
    ]);
    let ports = BTreeMap::from([
        ("route:AUTO:VLESS".to_string(), 20001u16),
        ("route:DE:VLESS".to_string(), 20002u16),
        ("route:RU:VLESS".to_string(), 20003u16),
    ]);
    let runtime = xray_route::prepare_runtime(&profile, None, &ips, &ports)
        .unwrap()
        .unwrap();
    let parsed_profile: Value = serde_json::from_str(&runtime.profile).unwrap();
    let auto_members = parsed_profile["outbounds"][0]["outbounds"]
        .as_array()
        .unwrap();
    assert!(auto_members.iter().any(|v| v == "route:DE:VLESS"));
    assert!(!auto_members.iter().any(|v| v == "route:RU:VLESS"));
}

#[test]
fn ffi_envelope_round_trip() {
    let tag = CString::new("route:DE:VLESS").unwrap();
    let ptr = ffi::deytt_route_parse_tag(tag.as_ptr());
    let text = unsafe { CStr::from_ptr(ptr) }.to_str().unwrap().to_string();
    ffi::deytt_core_free_string(ptr);
    let parsed: Value = serde_json::from_str(&text).unwrap();
    assert_eq!(parsed["ok"]["country"], "DE");
    assert_eq!(parsed["ok"]["protocol"], "VLESS");
}
