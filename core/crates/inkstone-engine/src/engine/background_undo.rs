use super::{Engine, GpuBackend, HistoryContents, InkResult, UndoArchive, HOT_UNDO_BUDGET_BYTES};

#[derive(Default)]
pub(super) struct BackgroundUndo {
    // Tickets from the previous enabled session can remain in the history entries.
    // Clear them when enabling so a new worker cannot adopt a stale adjacent pair.
    ticket: u64,
    job: Option<BackgroundArchive>,
}

struct BackgroundArchive {
    in_past: bool,
    worker: Option<std::thread::JoinHandle<InkResult<UndoArchive>>>,
}

impl Drop for BackgroundArchive {
    fn drop(&mut self) {
        // Engine teardown (including device recovery) must release the old GPU.
        if let Some(worker) = self.worker.take() {
            let _ = worker.join();
        }
    }
}

impl<G: GpuBackend> Engine<G> {
    pub fn set_background_undo(&mut self, enabled: bool) -> InkResult<()> {
        if enabled == self.background_undo.is_some() {
            return Ok(());
        }
        if enabled {
            for entry in self.past.iter_mut().chain(&mut self.future) {
                entry.archive_ticket = 0;
            }
            self.background_undo = Some(BackgroundUndo::default());
            if let Err(error) = self.trim_background_undo(false) {
                self.background_undo = None;
                return Err(error);
            }
        } else {
            // Finish the last worker while its anchor is still identifiable, then
            // drop the entire policy before resuming ordinary synchronous archiving.
            self.finish_archive_job();
            self.trim_undo_synchronously(false)?;
            self.background_undo = None;
        }
        Ok(())
    }

    pub fn poll_background_undo(&mut self) -> InkResult<()> {
        if self.background_undo.is_some() {
            self.trim_background_undo(false)?;
        }
        Ok(())
    }

    // False means the worker failed and synchronous trimming should enforce the limit.
    fn finish_archive_job(&mut self) -> bool {
        let state = self.background_undo.as_mut().unwrap();
        let Some(mut job) = state.job.take() else { return true };
        let Ok(Ok(archive)) = job.worker.take().unwrap().join() else { return false };
        let stack = if job.in_past { &mut self.past } else { &mut self.future };
        if let Some(index) = stack.windows(2).position(|pair| {
            pair.iter().all(|entry| entry.archive_ticket == state.ticket && entry.hot_snapshot().is_some())
        }) {
            stack[index].contents = HistoryContents::Cold(archive);
        }
        true
    }

    pub(super) fn trim_background_undo(&mut self, under_pressure: bool) -> InkResult<()> {
        let cost = self.hot_undo_cost();
        let must_drain = under_pressure || self.draining_undo_history
            || cost > self.hot_undo_limit.saturating_add(HOT_UNDO_BUDGET_BYTES);
        let pending = self.background_undo.as_ref().unwrap().job.as_ref();
        if let Some(job) = pending {
            if !must_drain && !job.worker.as_ref().unwrap().is_finished() {
                return Ok(());
            }
            if !self.finish_archive_job() {
                return self.trim_undo_synchronously(under_pressure);
            }
        }
        if must_drain {
            return self.trim_undo_synchronously(under_pressure);
        }
        if self.hot_undo_cost() <= self.hot_undo_limit {
            return Ok(());
        }
        let Some((in_past, index)) = self.archive_candidate() else { return Ok(()) };
        let stack = if in_past { &mut self.past } else { &mut self.future };
        let before = stack[index].hot_snapshot().unwrap().clone();
        let adjacent = stack[index + 1].hot_snapshot().unwrap().clone();
        let gpu = self.gpu.clone();
        let budget = self.undo_store.budget.clone();
        let worker = std::thread::Builder::new()
            .name("InkStone undo archive".into())
            .spawn(move || UndoArchive::archive(&before, &adjacent, gpu.as_ref(), budget));
        match worker {
            Ok(worker) => {
                let state = self.background_undo.as_mut().unwrap();
                state.ticket = state.ticket.wrapping_add(1).max(1);
                stack[index].archive_ticket = state.ticket;
                stack[index + 1].archive_ticket = state.ticket;
                state.job = Some(BackgroundArchive { in_past, worker: Some(worker) });
                Ok(())
            }
            Err(_) => self.trim_undo_synchronously(false),
        }
    }
}
