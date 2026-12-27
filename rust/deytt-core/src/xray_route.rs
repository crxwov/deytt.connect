use std::collections::BTreeMap;

use serde::Serialize;
use serde_json::{json, Map, Value};

use crate::{contains_auto_label, is_deytt_domain, is_fingerprint, is_uuid_d};

pub const AUTO_TAG: &str = "route:AUTO:VLESS";
const ALLOWED_ALPN: &[&str] = &["h2", "http/1.1", "h3"];
const ALLOWED_XHTTP_MODES: &[&str] = &["auto", "packet-up", "stream-up", "stream-one"];

#[derive(Debug, Clone, Serialize)]
pub struct PreparedRuntime {
    pub profile: String,
    pub xray: String,
    pub ports: Vec<u16>,
    pub local_ports: BTreeMap<String, u16>,
}

struct Route {
    tag: String,
    host: String,
    port: u16,
    uuid: String,
    stream: Value,
}

pub fn validate(profile: &str) -> Result<(), String> {
    let root = parse_object(profile)?;
    let _ = read_routes(&root)?;
    Ok(())
}

pub fn describe_transports(profile: &str) -> Result<BTreeMap<String, String>, String> {
    let root = parse_object(profile)?;
    let routes = read_routes(&root)?;
    let mut map = BTreeMap::new();
    for route in routes {
        if let Some(network) = route.stream.get("network").and_then(Value::as_str) {
            map.insert(route.tag, network.to_string());
        }
    }
    Ok(map)
}

pub fn route_tags(profile: &str) -> Vec<String> {
    let Ok(root) = parse_object(profile) else {
        return Vec::new();
    };
    let Some(entries) = root
        .get("deytt")
        .and_then(Value::as_object)
        .and_then(|e| e.get("xray_routes"))
        .and_then(Value::as_object)
        .and_then(|p| p.get("routes"))
        .and_then(Value::as_object)
    else {
        return Vec::new();
    };
    entries.keys().cloned().collect()
}

pub fn unique_hosts(profile: &str, selected_route_tag: Option<&str>) -> Result<Vec<String>, String> {
    let root = parse_object(profile)?;
    let mut routes = read_routes(&root)?;
    filter_selected(&mut routes, selected_route_tag);
    let mut hosts = Vec::new();
    for route in routes {
        if !hosts.contains(&route.host) {
            hosts.push(route.host);
        }
    }
    Ok(hosts)
}

pub fn prepare_runtime(
    profile: &str,
    selected_route_tag: Option<&str>,
    resolved_ips: &BTreeMap<String, String>,
    local_ports: &BTreeMap<String, u16>,
) -> Result<Option<PreparedRuntime>, String> {
    let mut root = parse_object(profile)?;
    let mut routes = read_routes(&root)?;
    if routes.is_empty() {
        return Ok(None);
    }
    filter_selected(&mut routes, selected_route_tag);
    if routes.is_empty() {
        return Ok(None);
    }

    let mut proxies = root
        .get("outbounds")
        .and_then(Value::as_array)
        .cloned()
        .ok_or_else(|| "Subscription has no outbounds.".to_string())?;
    let mut inbounds = Vec::with_capacity(routes.len());
    let mut outbounds = Vec::with_capacity(routes.len());
    let mut rules = Vec::with_capacity(routes.len());
    let mut ports = Vec::with_capacity(routes.len());
    let mut assigned_ports = BTreeMap::new();
    let has_auto = routes.iter().any(|r| r.tag == AUTO_TAG);
    let non_ru_tags: Vec<String> = routes
        .iter()
        .filter(|r| !r.tag.starts_with("route:RU:"))
        .map(|r| r.tag.clone())
        .collect();

    for route in routes {
        let address = resolved_ips
            .get(&route.host)
            .ok_or_else(|| "Xray endpoint has no IPv4 address.".to_string())?;
        let port = *local_ports
            .get(&route.tag)
            .ok_or_else(|| format!("Missing reserved local port for {}", route.tag))?;
        ports.push(port);
        assigned_ports.insert(route.tag.clone(), port);

        let inbound_tag = format!("local:{}", route.tag);
        inbounds.push(json!({
            "tag": inbound_tag,
            "listen": "127.0.0.1",
            "port": port,
            "protocol": "socks",
            "settings": { "auth": "noauth", "udp": true }
        }));
        outbounds.push(json!({
            "tag": route.tag,
            "protocol": "vless",
            "streamSettings": route.stream,
            "settings": {
                "vnext": [{
                    "address": address,
                    "port": route.port,
                    "users": [{ "id": route.uuid, "encryption": "none" }]
                }]
            }
        }));
        rules.push(json!({
            "type": "field",
            "inboundTag": [inbound_tag],
            "outboundTag": route.tag
        }));

        let proxy = json!({
            "type": "socks",
            "tag": route.tag,
            "server": "127.0.0.1",
            "server_port": port
        });
        if let Some(pos) = proxies
            .iter()
            .position(|item| item.as_object().and_then(|o| read_str(o, "tag")) == Some(&route.tag))
        {
            proxies[pos] = proxy;
        } else {
            proxies.push(proxy);
        }

        if !route.tag.starts_with("route:RU:") {
            add_to_selector(&mut proxies, &route.tag, contains_auto_label);
        }
        if route.tag != AUTO_TAG {
            if let Some((country_tag, _)) = route.tag.rsplit_once(':') {
                let target = country_tag.to_string();
                add_to_selector(&mut proxies, &route.tag, |t| t == target);
            }
        }
    }

    if has_auto {
        if let Some(auto) = proxies.iter_mut().filter_map(Value::as_object_mut).find(|item| {
            read_str(item, "tag")
                .map(contains_auto_label)
                .unwrap_or(false)
        }) {
            auto.insert(
                "outbounds".to_string(),
                Value::Array(non_ru_tags.into_iter().map(Value::String).collect()),
            );
            auto.remove("default");
        }
    }

    root.insert("outbounds".to_string(), Value::Array(proxies));
    let xray = json!({
        "log": { "loglevel": "warning" },
        "inbounds": inbounds,
        "outbounds": outbounds,
        "routing": { "rules": rules }
    });

    Ok(Some(PreparedRuntime {
        profile: serde_json::to_string(&Value::Object(root)).map_err(|e| e.to_string())?,
        xray: serde_json::to_string(&xray).map_err(|e| e.to_string())?,
        ports,
        local_ports: assigned_ports,
    }))
}

fn filter_selected(routes: &mut Vec<Route>, selected_route_tag: Option<&str>) {
    if let Some(selected) = selected_route_tag.filter(|s| !s.trim().is_empty()) {
        if selected != AUTO_TAG && !contains_auto_label(selected) {
            routes.retain(|r| r.tag == selected);
        }
    }
}

fn add_to_selector<F>(proxies: &mut [Value], route_tag: &str, matches: F)
where
    F: Fn(&str) -> bool,
{
    let Some(group) = proxies
        .iter_mut()
        .filter_map(Value::as_object_mut)
        .find(|item| read_str(item, "tag").map(&matches).unwrap_or(false))
    else {
        return;
    };
    if let Some(members) = group.get_mut("outbounds").and_then(Value::as_array_mut) {
        if !members.iter().any(|m| m.as_str() == Some(route_tag)) {
            members.push(Value::String(route_tag.to_string()));
        }
    }
}

fn is_valid_route_tag(tag: &str) -> bool {
    let Some(rest) = tag.strip_prefix("route:") else {
        return false;
    };
    let Some((scope, proto)) = rest.split_once(':') else {
        return false;
    };
    let valid_scope = scope == "AUTO"
        || (scope.len() == 2 && scope.bytes().all(|b| b.is_ascii_uppercase()));
    let valid_proto = (1..=20).contains(&proto.len())
        && proto
            .bytes()
            .all(|b| b.is_ascii_uppercase() || b.is_ascii_digit() || b == b'_');
    valid_scope && valid_proto
}

fn read_routes(root: &Map<String, Value>) -> Result<Vec<Route>, String> {
    let Some(ext) = root.get("deytt").and_then(Value::as_object) else {
        return Ok(Vec::new());
    };
    if !ext.contains_key("xray_routes") {
        return Ok(Vec::new());
    }
    let payload = ext
        .get("xray_routes")
        .and_then(Value::as_object)
        .ok_or_else(|| "Unsupported Xray routes metadata.".to_string())?;
    if payload.get("version").and_then(Value::as_i64) != Some(1) {
        return Err("Unsupported Xray routes metadata.".to_string());
    }
    let entries = payload
        .get("routes")
        .and_then(Value::as_object)
        .ok_or_else(|| "Unsupported Xray routes metadata.".to_string())?;
    if entries.len() > 32 {
        return Err("Unsupported Xray routes metadata.".to_string());
    }

    let mut routes = Vec::with_capacity(entries.len());
    for (tag, node) in entries {
        let entry = node
            .as_object()
            .ok_or_else(|| "Invalid Xray route.".to_string())?;
        if !is_valid_route_tag(tag) || read_str(entry, "protocol") != Some("vless") {
            return Err("Invalid Xray route.".to_string());
        }
        let host = read_str(entry, "host").unwrap_or("");
        let sni = read_str(entry, "sni").unwrap_or("");
        let port = entry.get("port").and_then(Value::as_i64).unwrap_or(0);
        let uuid = read_str(entry, "uuid").unwrap_or("");
        let fingerprint = read_str(entry, "fingerprint").unwrap_or("");
        let alpn = entry.get("alpn").and_then(Value::as_array);
        let valid_alpn = alpn
            .map(|a| {
                (1..=3).contains(&a.len())
                    && a.iter()
                        .all(|v| v.as_str().map(|s| ALLOWED_ALPN.contains(&s)).unwrap_or(false))
            })
            .unwrap_or(false);
        if !is_deytt_domain(host)
            || !is_deytt_domain(sni)
            || !(1..=65535).contains(&port)
            || !is_uuid_d(uuid)
            || !is_fingerprint(fingerprint)
            || !valid_alpn
        {
            return Err("Invalid Xray endpoint or TLS settings.".to_string());
        }

        let transport = read_str(entry, "transport").unwrap_or("");
        let mut stream = json!({
            "network": transport,
            "security": "tls",
            "tlsSettings": {
                "serverName": sni,
                "alpn": alpn.unwrap().clone(),
                "fingerprint": fingerprint
            }
        });
        match transport {
            "xhttp" | "ws" | "httpupgrade" => {
                let path = read_str(entry, "path").unwrap_or("");
                if !(1..=256).contains(&path.len())
                    || !path.starts_with('/')
                    || path.starts_with("//")
                    || path.chars().any(|c| c.is_whitespace() || c.is_control() || c == '#')
                {
                    return Err("Invalid Xray path.".to_string());
                }
                let mut settings = json!({ "path": path, "host": sni });
                if transport == "xhttp" {
                    let mode = read_str(entry, "mode").unwrap_or("");
                    if !ALLOWED_XHTTP_MODES.contains(&mode) {
                        return Err("Unsupported XHTTP mode.".to_string());
                    }
                    settings["mode"] = Value::String(mode.to_string());
                }
                stream[format!("{transport}Settings")] = settings;
            }
            "tcp" => {}
            _ => return Err("Unsupported Xray transport.".to_string()),
        }
        routes.push(Route {
            tag: tag.clone(),
            host: host.to_string(),
            port: port as u16,
            uuid: uuid.to_string(),
            stream,
        });
    }
    Ok(routes)
}

fn parse_object(raw: &str) -> Result<Map<String, Value>, String> {
    serde_json::from_str::<Value>(raw)
        .ok()
        .and_then(|v| v.as_object().cloned())
        .ok_or_else(|| "Subscription is invalid.".to_string())
}

fn read_str<'a>(map: &'a Map<String, Value>, key: &str) -> Option<&'a str> {
    map.get(key).and_then(Value::as_str)
}
