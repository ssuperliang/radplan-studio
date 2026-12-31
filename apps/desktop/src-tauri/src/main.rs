#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use serde::Serialize;

/// Versioned, non-clinical host information exposed to the shared shell.
/// Patient data, credentials and local backend secrets must never cross this boundary.
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct HostInfo {
    contract_version: u32,
    shell: &'static str,
    application_version: &'static str,
    operating_system: &'static str,
    architecture: &'static str,
    local_backend: &'static str,
}

#[tauri::command]
fn get_host_info() -> HostInfo {
    HostInfo {
        contract_version: 1,
        shell: "tauri-2",
        application_version: env!("CARGO_PKG_VERSION"),
        operating_system: std::env::consts::OS,
        architecture: std::env::consts::ARCH,
        // The prototype is connected-client only. A managed local service requires
        // a separately reviewed lifecycle, backup and repair design (F1.3/T1.2.5).
        local_backend: "not-installed",
    }
}

fn main() {
    tauri::Builder::default()
        .invoke_handler(tauri::generate_handler![get_host_info])
        .run(tauri::generate_context!())
        .expect("RadPlan Studio desktop host failed to start");
}
