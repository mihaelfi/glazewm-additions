//! The per-process history behind every process list: one value per active process for each of the last
//! `capacity` seconds, and the Now / Avg / Peak summary the popups show.

use std::{
    collections::{HashMap, VecDeque},
    hash::Hash,
};

pub struct Window<K, T> {
    capacity: usize,
    samples: VecDeque<Vec<(K, T)>>,
    /// How many samples mention each process, so names can be kept
    /// without scanning the whole window every second.
    counts: HashMap<K, u32>,
}

impl<K: Copy + Eq + Hash, T: Copy> Window<K, T> {
    pub fn new(capacity: usize) -> Self {
        Self { capacity, samples: VecDeque::with_capacity(capacity), counts: HashMap::new() }
    }

    /// Adds one second, dropping the oldest when the window is full.
    pub fn push(&mut self, sample: Vec<(K, T)>) {
        if self.samples.len() == self.capacity
            && let Some(oldest) = self.samples.pop_front()
        {
            for (key, _) in oldest {
                if let Some(count) = self.counts.get_mut(&key) {
                    *count -= 1;
                    if *count == 0 {
                        self.counts.remove(&key);
                    }
                }
            }
        }
        for (key, _) in &sample {
            *self.counts.entry(*key).or_default() += 1;
        }
        self.samples.push_back(sample);
    }

    pub fn contains(&self, key: &K) -> bool {
        self.counts.contains_key(key)
    }

    #[cfg(test)]
    pub fn is_empty(&self) -> bool {
        self.counts.is_empty()
    }

    #[cfg(test)]
    pub fn count(&self, key: &K) -> Option<u32> {
        self.counts.get(key).copied()
    }

    /// The last `window` seconds (fewer when the collector just started), newest first, and their count.
    pub fn recent(&self, window: usize) -> (usize, impl Iterator<Item = &Vec<(K, T)>>) {
        let window = window.min(self.samples.len());
        (window, self.samples.iter().rev().take(window))
    }

    pub fn latest(&self) -> impl Iterator<Item = &(K, T)> {
        self.samples.back().into_iter().flatten()
    }

    /// Current, average and peak of one value per process over the last `window` seconds. Seconds a process
    /// isn't in count as zero. Returns the seconds covered and one summary per process, in no particular order.
    pub fn summarize(&self, window: usize, value: impl Fn(T) -> u64) -> (usize, Vec<Summary<K>>) {
        let (window, summaries) = self.summarize_each(window, |item| [value(item)]);
        (window, summaries.into_iter().map(|[summary]| summary).collect())
    }

    /// Like `summarize` for `N` values per process at once (a total and its parts), in one pass over the window.
    /// Each value's peak is its own busiest second.
    pub fn summarize_each<const N: usize>(
        &self,
        window: usize,
        values: impl Fn(T) -> [u64; N],
    ) -> (usize, Vec<[Summary<K>; N]>) {
        let (window, samples) = self.recent(window);
        let mut totals: HashMap<K, [(u64, u64); N]> = HashMap::new();
        for sample in samples {
            for (key, item) in sample {
                let entry = totals.entry(*key).or_insert([(0, 0); N]);
                for ((sum, peak), value) in entry.iter_mut().zip(values(*item)) {
                    *sum += value;
                    *peak = (*peak).max(value);
                }
            }
        }
        let latest: HashMap<K, [u64; N]> = self.latest().map(|(key, item)| (*key, values(*item))).collect();
        let seconds = window.max(1) as u64;
        let summaries = totals
            .into_iter()
            .map(|(key, totals)| {
                let current = latest.get(&key).copied().unwrap_or([0; N]);
                std::array::from_fn(|index| Summary {
                    key,
                    current: current[index],
                    average: totals[index].0 / seconds,
                    peak: totals[index].1,
                })
            })
            .collect();
        (window, summaries)
    }
}

/// Hundredths of a percent to percent with one decimal, enough for display.
pub fn hundredths(value: u64) -> f32 {
    (value as f32 / 10.0).round() / 10.0
}

#[derive(Clone, Copy)]
pub struct Summary<K> {
    pub key: K,
    pub current: u64,
    pub average: u64,
    pub peak: u64,
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn summaries_count_missing_seconds_as_zero_and_drop_old_ones() {
        let mut window = Window::new(3);
        window.push(vec![(1, 90_u16)]);
        window.push(vec![(1, 30), (2, 10)]);
        window.push(vec![(2, 50)]);
        window.push(vec![(1, 60)]);
        assert_eq!(window.count(&1), Some(2), "the first second fell out");

        let (seconds, mut summaries) = window.summarize(900, u64::from);
        summaries.sort_by_key(|summary| summary.key);
        assert_eq!(seconds, 3);
        let one = &summaries[0];
        assert_eq!((one.current, one.average, one.peak), (60, 30, 60));
        let two = &summaries[1];
        assert_eq!((two.current, two.average, two.peak), (0, 20, 50));

        let (seconds, summaries) = window.summarize(1, u64::from);
        assert_eq!((seconds, summaries.len()), (1, 1));
    }
}
