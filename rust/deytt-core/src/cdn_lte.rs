use base64::engine::general_purpose::STANDARD;
use base64::Engine;
use serde_json::{json, Map, Value};

use crate::{contains_auto_label, is_uuid_d};

pub const ROUTE_TAG: &str = "route:DE:LTE";
const HOST: &str = "front.deytt.space";
const ALLOWED_FINGERPRINTS: &[&str] = &["chrome", "firefox", "random", "ios", "safari"];

pub fn attach(profile: &str, encoded_metadata: Option<&str>) -> Result<String, String> {
    let Some(encoded) = encoded_metadata.filter(|s| !s.trim().is_empty()) else {
        return Ok(profile.to_string());
    };
    if encoded.len() > 8192 {
        return Err("CDN LTE metadata is too large.".to_string());
    }
    let bytes = STANDARD
        .decode(encoded.as_bytes())
        .map_err(|_| "CDN LTE metadata is invalid.".to_string())?;
    let text = std::str::from_utf8(&bytes).map_err(|_| "CDN LTE metadata is invalid.".to_string())?;
    let metadata: Value =
        serde_json::from_str(text).map_err(|_| "CDN LTE metadata is invalid.".to_string())?;
    let meta_obj = metadata
        .as_object()
        .ok_or_else(|| "CDN LTE metadata is invalid.".to_string())?;
    if read_i64(meta_obj, "version") != Some(1) {
        return Err("CDN LTE metadata version is unsupported.".to_string());
    }
    let outbound = meta_obj
        .get("outbound")
        .and_then(Value::as_object)
        .ok_or_else(|| "CDN LTE metadata version is unsupported.".to_string())?;
    validate_outbound(outbound)?;

    let mut root = parse_object(profile, "Subscription is invalid.")?;
    let outbounds = root
        .get("outbounds")
        .and_then(Value::as_array)
        .ok_or_else(|| "Subscription has no outbounds.".to_string())?
        .clone();
    if outbounds
        .iter()
        .any(|item| item.as_object().and_then(|o| read_str(o, "tag")) == Some(ROUTE_TAG))
    {
        return Err("Subscription already contains the CDN LTE route.".to_string());
    }

    let ext = root
        .entry("deytt")
        .or_insert_with(|| Value::Object(Map::new()))
        .as_object_mut()
        .ok_or_else(|| "Subscription is invalid.".to_string())?;
    if ext.contains_key("cdn_lte") {
        return Err("Subscription already contains CDN LTE metadata.".to_string());
    }
    ext.insert("cdn_lte".to_string(), Value::Object(outbound.clone()));

    let mut updated = Vec::with_capacity(outbounds.len() + 1);
    let mut inserted = false;
    for item in outbounds {
        let is_auto = !inserted
            && item
                .as_object()
                .and_then(|o| read_str(o, "tag"))
                .map(contains_auto_label)
                .unwrap_or(false);
        let auto_type = item
            .as_object()
            .and_then(|o| read_str(o, "type"))
            .map(str::to_string);
        updated.push(item);
        if is_auto {
            if !matches!(auto_type.as_deref(), Some("urltest" | "selector")) {
                return Err("Automatic route has an unsupported type.".to_string());
            }
            updated.push(json!({
                "type": "socks",
                "tag": ROUTE_TAG,
                "server": "127.0.0.1",
                "server_port": 1
            }));
            inserted = true;
        }
    }
    if !inserted {
        return Err("Subscription has no automatic route.".to_string());
    }
    root.insert("outbounds".to_string(), Value::Array(updated));
    serde_json::to_string(&Value::Object(root)).map_err(|e| e.to_string())
}

pub fn has_valid_metadata(profile: &str) -> bool {
    let Ok(root) = parse_object(profile, "invalid") else {
        return false;
    };
    let Some(outbound) = root
        .get("deytt")
        .and_then(Value::as_object)
        .and_then(|ext| ext.get("cdn_lte"))
        .and_then(Value::as_object)
    else {
        return false;
    };
    if validate_outbound(outbound).is_err() {
        return false;
    }
    root.get("outbounds")
        .and_then(Value::as_array)
        .map(|items| {
            items.iter().any(|item| {
                item.as_object()
                    .map(|o| {
                        read_str(o, "tag") == Some(ROUTE_TAG)
                            && read_str(o, "type") == Some("socks")
                            && read_str(o, "server") == Some("127.0.0.1")
                            && read_i64(o, "server_port")
                                .map(|p| (1..=65535).contains(&p))
                                .unwrap_or(false)
                    })
                    .unwrap_or(false)
            })
        })
        .unwrap_or(false)
}

pub fn build_xray_config(
    profile: &str,
    socks_port: u16,
    resolved_ip: Option<&str>,
) -> Result<String, String> {
    if socks_port == 0 {
        return Err("CDN LTE SOCKS port is invalid.".to_string());
    }
    let root = parse_object(profile, "Subscription is invalid.")?;
    let mut outbound = root
        .get("deytt")
        .and_then(Value::as_object)
        .and_then(|ext| ext.get("cdn_lte"))
        .and_then(Value::as_object)
        .ok_or_else(|| "Subscription has no CDN LTE metadata.".to_string())?
        .clone();
    validate_outbound(&outbound)?;

    let ip = resolved_ip
        .filter(|s| !s.trim().is_empty())
        .unwrap_or("188.72.103.4");
    if let Some(server) = outbound
        .get_mut("settings")
        .and_then(Value::as_object_mut)
        .and_then(|s| s.get_mut("vnext"))
        .and_then(Value::as_array_mut)
        .and_then(|arr| arr.get_mut(0))
        .and_then(Value::as_object_mut)
    {
        server.insert("address".to_string(), Value::String(ip.to_string()));
    }

    let config = json!({
        "log": { "loglevel": "warning" },
        "dns": { "servers": ["77.88.8.8", "8.8.8.8", "localhost"] },
        "inbounds": [{
            "listen": "127.0.0.1",
            "port": socks_port,
            "protocol": "socks",
            "settings": { "auth": "noauth", "udp": true }
        }],
        "outbounds": [Value::Object(outbound)]
    });
    serde_json::to_string(&config).map_err(|e| e.to_string())
}

pub fn use_socks_port(
    profile: &str,
    socks_port: u16,
    resolved_ips: &[String],
) -> Result<String, String> {
    if socks_port == 0 {
        return Err("CDN LTE SOCKS port is invalid.".to_string());
    }
    let mut root = parse_object(profile, "Subscription is invalid.")?;
    let outbounds = root
        .get_mut("outbounds")
        .and_then(Value::as_array_mut)
        .ok_or_else(|| "Subscription has no local CDN LTE outbound.".to_string())?;
    let outbound = outbounds
        .iter_mut()
        .filter_map(Value::as_object_mut)
        .find(|item| read_str(item, "tag") == Some(ROUTE_TAG))
        .ok_or_else(|| "Subscription has no local CDN LTE outbound.".to_string())?;
    if read_str(outbound, "type") != Some("socks")
        || read_str(outbound, "server") != Some("127.0.0.1")
    {
        return Err("CDN LTE local outbound is invalid.".to_string());
    }
    outbound.insert("server_port".to_string(), Value::from(socks_port));

    if let Some(rules) = root
        .get_mut("route")
        .and_then(Value::as_object_mut)
        .and_then(|r| r.get_mut("rules"))
        .and_then(Value::as_array_mut)
    {
        let mut cidrs = vec![
            Value::String("188.72.103.0/24".to_string()),
            Value::String("77.88.8.8/32".to_string()),
            Value::String("8.8.8.8/32".to_string()),
            Value::String("1.1.1.1/32".to_string()),
        ];
        for ip in resolved_ips {
            let prefix = if ip.contains(':') { 128 } else { 32 };
            cidrs.push(Value::String(format!("{ip}/{prefix}")));
        }
        rules.insert(
            0,
            json!({
                "domain": [HOST],
                "domain_suffix": [".yccdn.ru", ".deytt.space"],
                "ip_cidr": cidrs,
                "outbound": "direct"
            }),
        );
    }

    if let Some(dns_rules) = root
        .get_mut("dns")
        .and_then(Value::as_object_mut)
        .and_then(|d| d.get_mut("rules"))
        .and_then(Value::as_array_mut)
    {
        dns_rules.insert(
            0,
            json!({
                "domain": [HOST],
                "domain_suffix": [".yccdn.ru", ".deytt.space"],
                "action": "route",
                "server": "local-dns"
            }),
        );
    }

    serde_json::to_string(&Value::Object(root)).map_err(|e| e.to_string())
}

fn validate_outbound(outbound: &Map<String, Value>) -> Result<(), String> {
    let err = || "CDN LTE XHTTP metadata is invalid.".to_string();
    if read_str(outbound, "tag") != Some(ROUTE_TAG)
        || read_str(outbound, "protocol") != Some("vless")
    {
        return Err(err());
    }
    let servers = outbound
        .get("settings")
        .and_then(Value::as_object)
        .and_then(|s| s.get("vnext"))
        .and_then(Value::as_array)
        .ok_or_else(err)?;
    if servers.len() != 1 {
        return Err(err());
    }
    let server = servers[0].as_object().ok_or_else(err)?;
    if read_str(server, "address") != Some(HOST) || read_i64(server, "port") != Some(443) {
        return Err(err());
    }
    let users = server.get("users").and_then(Value::as_array).ok_or_else(err)?;
    if users.len() != 1 {
        return Err(err());
    }
    let user = users[0].as_object().ok_or_else(err)?;
    let uuid = read_str(user, "id").ok_or_else(err)?;
    if !is_uuid_d(uuid) || read_str(user, "encryption") != Some("none") {
        return Err(err());
    }
    let stream = outbound
        .get("streamSettings")
        .and_then(Value::as_object)
        .ok_or_else(err)?;
    if read_str(stream, "network") != Some("xhttp") || read_str(stream, "security") != Some("tls") {
        return Err(err());
    }
    let tls = stream
        .get("tlsSettings")
        .and_then(Value::as_object)
        .ok_or_else(err)?;
    let fp = read_str(tls, "fingerprint").ok_or_else(err)?;
    if read_str(tls, "serverName") != Some(HOST) || !ALLOWED_FINGERPRINTS.contains(&fp) {
        return Err(err());
    }
    let alpn = tls.get("alpn").and_then(Value::as_array).ok_or_else(err)?;
    let has_h2 = alpn.iter().any(|v| v.as_str() == Some("h2"));
    let has_h1 = alpn.iter().any(|v| v.as_str() == Some("http/1.1"));
    if !has_h2 || !has_h1 {
        return Err(err());
    }
    let xhttp = stream
        .get("xhttpSettings")
        .and_then(Value::as_object)
        .ok_or_else(err)?;
    let path = read_str(xhttp, "path").ok_or_else(err)?;
    if !(2..=256).contains(&path.len())
        || !path.starts_with('/')
        || read_str(xhttp, "mode") != Some("packet-up")
    {
        return Err(err());
    }
    let extra = xhttp
        .get("extra")
        .and_then(Value::as_object)
        .ok_or_else(err)?;
    if read_str(extra, "uplinkHTTPMethod") != Some("GET")
        || read_str(extra, "uplinkDataPlacement") != Some("header")
        || read_str(extra, "uplinkDataKey") != Some("data")
        || read_i64(extra, "scMaxEachPostBytes") != Some(4096)
        || read_i64(extra, "scMinPostsIntervalMs") != Some(30)
        || read_i64(extra, "serverMaxHeaderBytes") != Some(32768)
        || extra.get("noSSEHeader").and_then(Value::as_bool) != Some(true)
    {
        return Err(err());
    }
    Ok(())
}

fn parse_object(raw: &str, msg: &str) -> Result<Map<String, Value>, String> {
    serde_json::from_str::<Value>(raw)
        .ok()
        .and_then(|v| v.as_object().cloned())
        .ok_or_else(|| msg.to_string())
}

fn read_str<'a>(map: &'a Map<String, Value>, key: &str) -> Option<&'a str> {
    map.get(key).and_then(Value::as_str)
}

fn read_i64(map: &Map<String, Value>, key: &str) -> Option<i64> {
    map.get(key).and_then(Value::as_i64)
}
