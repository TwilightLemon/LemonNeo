mod bridge;
mod http;
mod protocol;

use std::io::{self, BufRead, Write};
use std::path::PathBuf;
use std::sync::Arc;

use bridge::Bridge;
use protocol::{RpcRequest, RpcResponse};

fn main() {
    if let Err(error) = run() {
        eprintln!("apple-music bridge: {error}");
        std::process::exit(1);
    }
}

fn run() -> Result<(), String> {
    let mut data_dir = None;
    let mut args = std::env::args().skip(1);
    while let Some(arg) = args.next() {
        if arg == "--data-dir" {
            data_dir = Some(PathBuf::from(
                args.next()
                    .ok_or_else(|| "--data-dir needs a path".to_string())?,
            ));
        } else if arg == "--version" {
            println!("lemonneo-apple-music-bridge {}", env!("CARGO_PKG_VERSION"));
            return Ok(());
        } else {
            return Err(format!("unknown argument: {arg}"));
        }
    }
    let data_dir = data_dir.ok_or_else(|| "--data-dir is required".to_string())?;
    std::fs::create_dir_all(&data_dir).map_err(|error| format!("data folder: {error}"))?;

    let runtime = tokio::runtime::Builder::new_multi_thread()
        .worker_threads(2)
        .enable_all()
        .build()
        .map_err(|error| format!("runtime: {error}"))?;
    let handle = runtime.handle().clone();
    let bridge = Arc::new(Bridge::new(data_dir, handle.clone()));
    let port = runtime
        .block_on(http::start(bridge.clone()))
        .map_err(|error| format!("stream server: {error}"))?;
    bridge.set_base_url(format!("http://127.0.0.1:{port}"));
    Bridge::start_maintenance(bridge.clone());

    let stdout = io::stdout();
    let mut output = stdout.lock();
    writeln!(
        output,
        "{}",
        serde_json::json!({ "event": "ready", "protocol": 1 })
    )
    .map_err(|error| format!("write: {error}"))?;
    output.flush().map_err(|error| format!("write: {error}"))?;

    let stdin = io::stdin();
    for line in stdin.lock().lines() {
        let line = line.map_err(|error| format!("read: {error}"))?;
        if line.trim().is_empty() {
            continue;
        }
        let request: RpcRequest = match serde_json::from_str(&line) {
            Ok(request) => request,
            Err(error) => {
                write_response(
                    &mut output,
                    &RpcResponse::failure(None, "invalidRequest", &error.to_string()),
                )?;
                continue;
            }
        };
        let response = match runtime.block_on(bridge.dispatch(&request.method, request.params)) {
            Ok(result) => RpcResponse::success(request.id, result),
            Err(error) => RpcResponse::failure(request.id, error.code(), &error.to_string()),
        };
        let stop = request.method == "shutdown";
        write_response(&mut output, &response)?;
        if stop {
            break;
        }
    }
    bridge.close_all();
    Ok(())
}

fn write_response(output: &mut impl Write, response: &RpcResponse) -> Result<(), String> {
    serde_json::to_writer(&mut *output, response).map_err(|error| format!("write: {error}"))?;
    output
        .write_all(b"\n")
        .map_err(|error| format!("write: {error}"))?;
    output.flush().map_err(|error| format!("write: {error}"))
}
