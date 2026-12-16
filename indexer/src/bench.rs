//! Search timings on a copy of a real snapshot (not run by default). Set GLAZEINDEX_BENCH to
//! `<folder>;<serial hex>;<letter>` and run `cargo test --release bench_snapshot -- --ignored --nocapture`.

use std::time::Instant;

use crate::index::fixture::rules;
use crate::search::{parse, search};

const QUERIES: &[&str] = &[
    "tfs base", "base tfs", "tooltips", "glaze launcher", "launcher search cs", "program files microsoft", "rep",
    "src/tools", r"launcher\search", "sort:size readme", "*.cs launcher",
];

#[test]
#[ignore]
fn bench_snapshot() {
    let spec = std::env::var("GLAZEINDEX_BENCH").expect("GLAZEINDEX_BENCH=<folder>;<serial hex>;<letter>");
    let parts: Vec<&str> = spec.split(';').collect();
    let serial = u32::from_str_radix(parts[1], 16).unwrap();
    let letter = parts[2].chars().next().unwrap();
    let mut index = crate::snapshot::load(std::path::Path::new(parts[0]), serial, letter).expect("snapshot").index;
    index.refresh(&rules());
    let runs: usize = std::env::var("GLAZEINDEX_BENCH_RUNS").ok().and_then(|r| r.parse().ok()).unwrap_or(15);
    println!("entries {}", index.len());
    for _ in 0..3 { for q in QUERIES { search(&[&index], &parse(q, false), None, 20); } }
    let mut times = vec![Vec::new(); QUERIES.len()];
    let mut matches = vec![0; QUERIES.len()];
    for _ in 0..runs {
        for (k, q) in QUERIES.iter().enumerate() {
            let started = Instant::now();
            let outcome = search(&[&index], &parse(q, false), None, 20);
            times[k].push(started.elapsed().as_secs_f64() * 1000.0);
            matches[k] = outcome.matches;
        }
    }
    for (k, q) in QUERIES.iter().enumerate() {
        times[k].sort_by(|a, b| a.partial_cmp(b).unwrap());
        println!("BENCH\t{q}\t{:.1}\t{}", times[k][times[k].len() / 2], matches[k]);
    }
}
