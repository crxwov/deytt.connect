use serde::Serialize;

const SUPPORTED_PROTOCOLS: &[&str] = &["VLESS", "TROJAN", "HYSTERIA2", "TUIC", "ANYTLS", "L3AP"];

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct ParsedRouteTag {
    pub country: String,
    pub protocol: String,
}

/// Returns true for two uppercase ASCII letters (`AA`..=`ZZ`).
pub fn is_country_code(code: &str) -> bool {
    let bytes = code.as_bytes();
    bytes.len() == 2 && bytes[0].is_ascii_uppercase() && bytes[1].is_ascii_uppercase()
}

/// Parses `route:<CC>:<PROTOCOL>` tags used by the catalog and engines.
pub fn parse_tag(tag: &str) -> Option<ParsedRouteTag> {
    let rest = tag.strip_prefix("route:")?;
    let (country, protocol) = rest.split_once(':')?;
    if !is_country_code(country) || !SUPPORTED_PROTOCOLS.contains(&protocol) {
        return None;
    }
    Some(ParsedRouteTag {
        country: country.to_string(),
        protocol: protocol.to_string(),
    })
}

/// Converts a two-letter country code to its regional-indicator flag emoji.
pub fn flag_emoji(code: &str) -> String {
    if !is_country_code(code) {
        return "\u{25C9}".to_string();
    }
    let bytes = code.as_bytes();
    let first = char::from_u32(0x1F1E6 + u32::from(bytes[0] - b'A')).unwrap_or('\u{25C9}');
    let second = char::from_u32(0x1F1E6 + u32::from(bytes[1] - b'A')).unwrap_or('\u{25C9}');
    let mut out = String::with_capacity(8);
    out.push(first);
    out.push(second);
    out
}
