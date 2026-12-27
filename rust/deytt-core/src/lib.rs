pub mod cdn_lte;
pub mod ffi;
pub mod local_bypass;
pub mod probe_scoring;
pub mod route_region;
pub mod xray_route;

#[cfg(target_os = "android")]
pub mod jni_bridge;

/// Validates a lowercase hostname ending with `deytt.space`.
pub fn is_deytt_domain(value: &str) -> bool {
    if value.is_empty() || value.len() > 253 {
        return false;
    }
    if value != "deytt.space" && !value.ends_with(".deytt.space") {
        return false;
    }
    value.split('.').all(|label| {
        if label.is_empty() || label.len() > 63 {
            return false;
        }
        let bytes = label.as_bytes();
        let is_alnum = |b: u8| b.is_ascii_lowercase() || b.is_ascii_digit();
        is_alnum(bytes[0])
            && is_alnum(bytes[bytes.len() - 1])
            && bytes.iter().all(|&b| is_alnum(b) || b == b'-')
    })
}

/// Validates a canonical hyphenated UUID (`xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx`).
pub fn is_uuid_d(value: &str) -> bool {
    let bytes = value.as_bytes();
    if bytes.len() != 36 {
        return false;
    }
    for (i, &b) in bytes.iter().enumerate() {
        if matches!(i, 8 | 13 | 18 | 23) {
            if b != b'-' {
                return false;
            }
        } else if !b.is_ascii_hexdigit() {
            return false;
        }
    }
    true
}

/// Validates a TLS fingerprint token (`[a-z0-9_]{1,32}`).
pub fn is_fingerprint(value: &str) -> bool {
    (1..=32).contains(&value.len())
        && value
            .bytes()
            .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'_')
}

/// Case-insensitive substring check matching `автоподбор`.
pub fn contains_auto_label(tag: &str) -> bool {
    tag.to_lowercase().contains("автоподбор")
}
