//! Headless Direct3D 12 verification suite, pixel parity checks,
//! G-Sync anti-flicker audit, and performance benchmarks for InkStone Windows.

pub mod benchmark;
pub mod gsync_audit;
pub mod psd_fixture;
pub mod stats;
pub mod verify_engine;
pub mod verify_gpu;
pub mod verify_io;

/// Placeholder benchmark stub preserved until full GPU/engine crates land.
#[derive(Debug, Default)]
pub struct BenchSuiteStub;
