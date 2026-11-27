//! CLI runner for InkStone Windows verification, G-Sync audit, and RTX 5070 Ti benchmarks.

use inkstone_bench::benchmark::run_rtx5070ti_benchmark;
use inkstone_bench::gsync_audit::audit_gsync_contract;
use inkstone_bench::verify_engine::run_engine_verifications;
use inkstone_bench::verify_gpu::run_gpu_verifications;
use inkstone_bench::verify_io::run_io_verifications;
use std::env;
use std::path::PathBuf;
use std::process::ExitCode;

fn locate_repo_root() -> PathBuf {
    let manifest_dir = PathBuf::from(env!("CARGO_MANIFEST_DIR"));
    manifest_dir
        .parent()
        .and_then(|p| p.parent())
        .and_then(|p| p.parent())
        .expect("inkstone-bench must live at <repo>/core/crates/inkstone-bench")
        .to_path_buf()
}

fn main() -> ExitCode {
    let args: Vec<String> = env::args().skip(1).collect();
    let run_all = args.is_empty() || args.iter().any(|a| a == "--all");
    let run_verify = run_all || args.iter().any(|a| a == "--verify");
    let run_audit = run_all || args.iter().any(|a| a == "--audit-gsync");
    let run_bench = run_all || args.iter().any(|a| a == "--bench");

    if run_verify {
        match run_io_verifications() {
            Ok(n) => println!("PASS: inkstone-io verification ({n} checks)"),
            Err(err) => {
                eprintln!("FAIL: inkstone-io verification: {err}");
                return ExitCode::FAILURE;
            }
        }
        match run_gpu_verifications() {
            Ok(n) => println!("PASS: inkstone-gpu verification ({n} checks)"),
            Err(err) => {
                eprintln!("FAIL: inkstone-gpu verification: {err}");
                return ExitCode::FAILURE;
            }
        }
        match run_engine_verifications() {
            Ok(n) => println!("PASS: inkstone-engine verification ({n} checks)"),
            Err(err) => {
                eprintln!("FAIL: inkstone-engine verification: {err}");
                return ExitCode::FAILURE;
            }
        }
    }

    if run_audit {
        let root = locate_repo_root();
        match audit_gsync_contract(&root) {
            Ok(report) => {
                println!("G-Sync Audit ({} files scanned):", report.files_scanned.len());
                for line in &report.findings {
                    println!("  {line}");
                }
                if !report.passed {
                    return ExitCode::FAILURE;
                }
            }
            Err(err) => {
                eprintln!("G-Sync audit pending/error: {err}");
                if args.iter().any(|a| a == "--audit-gsync") {
                    return ExitCode::FAILURE;
                }
            }
        }
    }

    if run_bench {
        match run_rtx5070ti_benchmark() {
            Ok(suite) => {
                println!(
                    "Benchmark GPU: {} (VRAM {:.2} GiB, typedUAV={}, pingpong={})",
                    suite.gpu_info.adapter_name,
                    suite.gpu_info.dedicated_video_memory as f64 / (1024.0 * 1024.0 * 1024.0),
                    suite.gpu_info.typed_uav_load_additional_formats,
                    suite.gpu_info.using_pingpong_fallback,
                );
                println!(
                    "3000x4000 / 2 full raster layers + paper / spectral on / 2048x1800 offscreen composite / 8 warmup + 120 timed frames"
                );
                for row in &suite.rows {
                    println!(
                        "  {:<12} {:>5.0} px   p50 {:>6.2} ms   p95 {:>6.2} ms   p99 {:>6.2} ms",
                        row.label,
                        row.size_px,
                        row.summary.p50_ms,
                        row.summary.p95_ms,
                        row.summary.p99_ms
                    );
                }
                println!(
                    "Working raster tiles: {} composited: {}",
                    suite.working_raster_tiles, suite.composited_tiles
                );
            }
            Err(err) => {
                eprintln!("FAIL: RTX 5070 Ti benchmark: {err}");
                return ExitCode::FAILURE;
            }
        }
    }

    ExitCode::SUCCESS
}
