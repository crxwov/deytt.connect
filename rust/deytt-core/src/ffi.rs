use std::collections::BTreeMap;
use std::ffi::{CStr, CString};
use std::os::raw::c_char;

use serde::Serialize;
use serde_json::{json, Value};

use crate::{cdn_lte, local_bypass, probe_scoring, route_region, xray_route};

fn read_arg(ptr: *const c_char) -> Result<String, String> {
    if ptr.is_null() {
        return Err("null pointer argument".to_string());
    }
    unsafe { CStr::from_ptr(ptr) }
        .to_str()
        .map(|s| s.to_string())
        .map_err(|_| "invalid utf-8 argument".to_string())
}

fn read_opt_arg(ptr: *const c_char) -> Result<Option<String>, String> {
    if ptr.is_null() {
        return Ok(None);
    }
    read_arg(ptr).map(Some)
}

fn into_c_string(value: Value) -> *mut c_char {
    let text = serde_json::to_string(&value)
        .unwrap_or_else(|_| r#"{"err":"serialization failure"}"#.to_string());
    CString::new(text)
        .unwrap_or_else(|_| CString::new(r#"{"err":"interior nul byte"}"#).unwrap())
        .into_raw()
}

fn envelope<T: Serialize>(result: Result<T, String>) -> *mut c_char {
    match result {
        Ok(ok) => into_c_string(json!({ "ok": ok })),
        Err(err) => into_c_string(json!({ "err": err })),
    }
}

#[no_mangle]
pub extern "C" fn deytt_core_free_string(ptr: *mut c_char) {
    if !ptr.is_null() {
        unsafe {
            let _ = CString::from_raw(ptr);
        }
    }
}

#[no_mangle]
pub extern "C" fn deytt_route_is_country_code(code: *const c_char) -> *mut c_char {
    envelope(read_arg(code).map(|s| route_region::is_country_code(&s)))
}

#[no_mangle]
pub extern "C" fn deytt_route_parse_tag(tag: *const c_char) -> *mut c_char {
    envelope(read_arg(tag).map(|s| route_region::parse_tag(&s)))
}

#[no_mangle]
pub extern "C" fn deytt_route_flag(code: *const c_char) -> *mut c_char {
    envelope(read_arg(code).map(|s| route_region::flag_emoji(&s)))
}

#[no_mangle]
pub extern "C" fn deytt_local_bypass_recommend(
    results_json: *const c_char,
    current: *const c_char,
) -> *mut c_char {
    let result = (|| {
        let raw = read_arg(results_json)?;
        let cur = read_arg(current)?;
        let results: Vec<local_bypass::LocalStrategyResult> =
            serde_json::from_str(&raw).map_err(|e| format!("invalid results json: {e}"))?;
        Ok(local_bypass::recommend_strategy(&results, &cur))
    })();
    envelope(result)
}

#[no_mangle]
pub extern "C" fn deytt_probe_grade(samples_json: *const c_char) -> *mut c_char {
    let result = (|| {
        let raw = read_arg(samples_json)?;
        let samples: Vec<probe_scoring::RouteProbeSample> =
            serde_json::from_str(&raw).map_err(|e| format!("invalid samples json: {e}"))?;
        Ok(probe_scoring::grade(&samples))
    })();
    envelope(result)
}

#[no_mangle]
pub extern "C" fn deytt_probe_grade_by_latency(samples_json: *const c_char) -> *mut c_char {
    let result = (|| {
        let raw = read_arg(samples_json)?;
        let samples: Vec<probe_scoring::RouteProbeSample> =
            serde_json::from_str(&raw).map_err(|e| format!("invalid samples json: {e}"))?;
        Ok(probe_scoring::grade_by_latency(&samples))
    })();
    envelope(result)
}

#[no_mangle]
pub extern "C" fn deytt_cdn_lte_attach(
    profile_json: *const c_char,
    encoded_metadata: *const c_char,
) -> *mut c_char {
    let result = (|| {
        let profile = read_arg(profile_json)?;
        let meta = read_opt_arg(encoded_metadata)?;
        cdn_lte::attach(&profile, meta.as_deref())
    })();
    envelope(result)
}

#[no_mangle]
pub extern "C" fn deytt_cdn_lte_has_valid_metadata(profile_json: *const c_char) -> *mut c_char {
    envelope(read_arg(profile_json).map(|p| cdn_lte::has_valid_metadata(&p)))
}

#[no_mangle]
pub extern "C" fn deytt_cdn_lte_build_xray_config(
    profile_json: *const c_char,
    socks_port: u16,
    resolved_ip: *const c_char,
) -> *mut c_char {
    let result = (|| {
        let profile = read_arg(profile_json)?;
        let ip = read_opt_arg(resolved_ip)?;
        cdn_lte::build_xray_config(&profile, socks_port, ip.as_deref())
    })();
    envelope(result)
}

#[no_mangle]
pub extern "C" fn deytt_cdn_lte_use_socks_port(
    profile_json: *const c_char,
    socks_port: u16,
    resolved_ips_json: *const c_char,
) -> *mut c_char {
    let result = (|| {
        let profile = read_arg(profile_json)?;
        let ips_raw = read_opt_arg(resolved_ips_json)?;
        let ips: Vec<String> = match ips_raw {
            Some(s) if !s.trim().is_empty() => {
                serde_json::from_str(&s).map_err(|e| format!("invalid resolved_ips json: {e}"))?
            }
            _ => Vec::new(),
        };
        cdn_lte::use_socks_port(&profile, socks_port, &ips)
    })();
    envelope(result)
}

#[no_mangle]
pub extern "C" fn deytt_xray_validate(profile_json: *const c_char) -> *mut c_char {
    envelope(read_arg(profile_json).and_then(|p| xray_route::validate(&p).map(|_| true)))
}

#[no_mangle]
pub extern "C" fn deytt_xray_describe_transports(profile_json: *const c_char) -> *mut c_char {
    envelope(read_arg(profile_json).and_then(|p| xray_route::describe_transports(&p)))
}

#[no_mangle]
pub extern "C" fn deytt_xray_route_tags(profile_json: *const c_char) -> *mut c_char {
    envelope(read_arg(profile_json).map(|p| xray_route::route_tags(&p)))
}

#[no_mangle]
pub extern "C" fn deytt_xray_unique_hosts(
    profile_json: *const c_char,
    selected_route_tag: *const c_char,
) -> *mut c_char {
    let result = (|| {
        let profile = read_arg(profile_json)?;
        let selected = read_opt_arg(selected_route_tag)?;
        xray_route::unique_hosts(&profile, selected.as_deref())
    })();
    envelope(result)
}

#[no_mangle]
pub extern "C" fn deytt_xray_prepare_runtime(
    profile_json: *const c_char,
    selected_route_tag: *const c_char,
    resolved_ips_json: *const c_char,
    local_ports_json: *const c_char,
) -> *mut c_char {
    let result = (|| {
        let profile = read_arg(profile_json)?;
        let selected = read_opt_arg(selected_route_tag)?;
        let ips_raw = read_arg(resolved_ips_json)?;
        let ports_raw = read_arg(local_ports_json)?;
        let ips: BTreeMap<String, String> =
            serde_json::from_str(&ips_raw).map_err(|e| format!("invalid resolved_ips json: {e}"))?;
        let ports: BTreeMap<String, u16> =
            serde_json::from_str(&ports_raw).map_err(|e| format!("invalid local_ports json: {e}"))?;
        xray_route::prepare_runtime(&profile, selected.as_deref(), &ips, &ports)
    })();
    envelope(result)
}
