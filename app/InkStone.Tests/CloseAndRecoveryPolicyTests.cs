using System;
using System.IO;
using InkStone.App.Models;
using InkStone.App.Native;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace InkStone.Tests;

[TestClass]
public sealed class CloseAndRecoveryPolicyTests
{
    [TestMethod]
    public void CloseFlowPolicy_EvaluatesAllCloseStatesDeterministically()
    {
        // Clean, idle, not recovering -> allow immediate close
        Assert.AreEqual(
            CloseFlowAction.AllowImmediateClose,
            CloseFlowPolicy.EvaluateClose(isDirtyOrTransforming: false, isRecovering: false, isSaveInProgress: false, forceClose: false));

        // Force close always allows immediate close regardless of dirty/recovering/saving
        Assert.AreEqual(
            CloseFlowAction.AllowImmediateClose,
            CloseFlowPolicy.EvaluateClose(isDirtyOrTransforming: true, isRecovering: true, isSaveInProgress: true, forceClose: true));

        // Active save takes precedence over dirty/recovering so we await its completion first
        Assert.AreEqual(
            CloseFlowAction.AwaitSaveAndReevaluate,
            CloseFlowPolicy.EvaluateClose(isDirtyOrTransforming: true, isRecovering: true, isSaveInProgress: true, forceClose: false));

        // Recovering GPU prompts user instead of hard-locking window
        Assert.AreEqual(
            CloseFlowAction.PromptRecoveringClose,
            CloseFlowPolicy.EvaluateClose(isDirtyOrTransforming: true, isRecovering: true, isSaveInProgress: false, forceClose: false));

        // Dirty document triggers async save + fallback dialog if save fails
        Assert.AreEqual(
            CloseFlowAction.SaveThenCloseOrPrompt,
            CloseFlowPolicy.EvaluateClose(isDirtyOrTransforming: true, isRecovering: false, isSaveInProgress: false, forceClose: false));
    }

    [TestMethod]
    public void CloseFlowPolicy_PreservesDirtyRecoveryCheckpointUnlessCleanOrExplicitlyDiscarded()
    {
        // Unguarded close while dirty must preserve checkpoint (#10)
        Assert.IsFalse(CloseFlowPolicy.ShouldDeleteCheckpointOnDispose(isRecovering: false, isDirtyOrTransforming: true, explicitlyDiscarded: false));

        // Unguarded close while recovering must preserve checkpoint
        Assert.IsFalse(CloseFlowPolicy.ShouldDeleteCheckpointOnDispose(isRecovering: true, isDirtyOrTransforming: false, explicitlyDiscarded: false));

        // Explicit user "Discard & Quit" while recovering cleans up checkpoint (#11)
        Assert.IsTrue(CloseFlowPolicy.ShouldDeleteCheckpointOnDispose(isRecovering: true, isDirtyOrTransforming: true, explicitlyDiscarded: true));

        // Clean saved document cleans up checkpoint
        Assert.IsTrue(CloseFlowPolicy.ShouldDeleteCheckpointOnDispose(isRecovering: false, isDirtyOrTransforming: false, explicitlyDiscarded: false));

        // Explicit user "Discard & Quit" cleans up checkpoint (#11)
        Assert.IsTrue(CloseFlowPolicy.ShouldDeleteCheckpointOnDispose(isRecovering: false, isDirtyOrTransforming: true, explicitlyDiscarded: true));
    }

    [TestMethod]
    public void IdleCheckpointGate_DefersUntilThreeSecondsIdleAndAdvancesInterval()
    {
        var gate = new IdleCheckpointGate(initialNowMs: 1_000, intervalMs: 30_000, idleThresholdMs: 3_000);

        // Before 30s interval -> false
        Assert.IsFalse(gate.ShouldStartCheckpoint(29_000, isNativeLoaded: true, isGalleryVisible: false, isBusy: false));

        // Activity at 30_500 -> at 31_000 only 500ms idle -> deferred (#19)
        gate.MarkActivity(30_500);
        Assert.IsFalse(gate.ShouldStartCheckpoint(31_000, isNativeLoaded: true, isGalleryVisible: false, isBusy: false));
        Assert.IsFalse(gate.ShouldStartCheckpoint(33_499, isNativeLoaded: true, isGalleryVisible: false, isBusy: false));

        // Gallery visible or busy suppresses checkpoint without advancing schedule
        Assert.IsFalse(gate.ShouldStartCheckpoint(33_500, isNativeLoaded: true, isGalleryVisible: true, isBusy: false));
        Assert.IsFalse(gate.ShouldStartCheckpoint(33_500, isNativeLoaded: true, isGalleryVisible: false, isBusy: true));

        // At 33_500 (3000ms idle) -> triggers and schedules next for 63_500
        Assert.IsTrue(gate.ShouldStartCheckpoint(33_500, isNativeLoaded: true, isGalleryVisible: false, isBusy: false));
        Assert.AreEqual(63_500, gate.NextCheckpointMs);

        // Immediately after -> false until next interval
        Assert.IsFalse(gate.ShouldStartCheckpoint(34_000, isNativeLoaded: true, isGalleryVisible: false, isBusy: false));
    }

    [TestMethod]
    public void RecoveryRetryPolicy_CapsSilentRetriesAndSupportsManualReset()
    {
        var policy = new RecoveryRetryPolicy(maxSilentRetries: 3);
        Assert.IsFalse(policy.HasExceededRetries);
        Assert.IsFalse(policy.RecordFailedAttempt()); // 1
        Assert.IsFalse(policy.RecordFailedAttempt()); // 2
        Assert.IsTrue(policy.RecordFailedAttempt());  // 3 -> transition to failed!
        Assert.IsTrue(policy.HasExceededRetries);
        Assert.IsFalse(policy.RecordFailedAttempt()); // already failed -> no duplicate notification

        policy.ResetForManualRetry();
        Assert.IsFalse(policy.HasExceededRetries);
        Assert.AreEqual(0, policy.FailedAttempts);

        policy.RecordFailedAttempt();
        policy.RecordSucceeded();
        Assert.AreEqual(0, policy.FailedAttempts);
    }

    [TestMethod]
    public void RenderErrorBackoffPolicy_SchedulesBoundedBackoffAndEscalatesOnce()
    {
        var backoff = new RenderErrorBackoffPolicy();

        var r1 = backoff.RecordError();
        Assert.IsTrue(r1.ShouldRetry);
        Assert.AreEqual(100, r1.DelayMs);
        Assert.IsFalse(r1.ShouldEscalate);

        var r2 = backoff.RecordError();
        Assert.IsTrue(r2.ShouldRetry);
        Assert.AreEqual(250, r2.DelayMs);
        Assert.IsFalse(r2.ShouldEscalate);

        var r3 = backoff.RecordError();
        Assert.IsTrue(r3.ShouldRetry);
        Assert.AreEqual(500, r3.DelayMs);
        Assert.IsFalse(r3.ShouldEscalate);

        // 4th consecutive error -> stop retrying and escalate once
        var r4 = backoff.RecordError();
        Assert.IsFalse(r4.ShouldRetry);
        Assert.AreEqual(0, r4.DelayMs);
        Assert.IsTrue(r4.ShouldEscalate);
        Assert.IsTrue(backoff.IsExhausted);

        // 5th consecutive error -> no duplicate escalation spam
        var r5 = backoff.RecordError();
        Assert.IsFalse(r5.ShouldRetry);
        Assert.IsFalse(r5.ShouldEscalate);

        // Success resets completely
        backoff.RecordSuccess();
        Assert.AreEqual(0, backoff.ConsecutiveErrors);
        Assert.IsFalse(backoff.IsExhausted);
        var rAfter = backoff.RecordError();
        Assert.IsTrue(rAfter.ShouldRetry);
        Assert.AreEqual(100, rAfter.DelayMs);
    }

    [TestMethod]
    public unsafe void TwoPhaseSaveSnapshot_WritesOffLockAndRespectsStaleRevisionGuard()
    {
        Assert.AreEqual(InkStoneNative.ExpectedAbiVersion, InkStoneNative.inkstone_abi_version());

        // Null-safe snapshot free
        InkStoneNative.inkstone_doc_snapshot_free(0);

        nint engine = InkStoneNative.inkstone_engine_create(256, 256, 144, InkColorSpace.SRgb, 1);
        Assert.AreNotEqual((nint)0, engine);
        string tempPath = Path.Combine(Path.GetTempPath(), $"inkstone_save_snapshot_{Guid.NewGuid():N}.inkstone");
        try
        {
            // Paint a stroke so the document is dirty at rev1
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_stroke_begin_ex(engine, InkTool.Brush, null, 0, 0));
            var s = new InkPenSample { X = 64, Y = 64, Pressure = 1f, Timestamp = 0.01 };
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_stroke_push_samples_with_angle(engine, &s, 1, out _));
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_stroke_end(engine));

            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_doc_get_info(engine, out var info1));
            Assert.AreEqual((byte)1, info1.IsDirty);

            // Capture snapshot at rev1
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_doc_capture_save_snapshot(engine, out nint snap1, out ulong rev1));
            Assert.AreNotEqual((nint)0, snap1);
            Assert.AreEqual(info1.Revision, rev1);

            // Concurrent stroke advances revision to rev2 while snap1 writes off-lock
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_stroke_begin_ex(engine, InkTool.Brush, null, 0, 0));
            var s2 = new InkPenSample { X = 128, Y = 128, Pressure = 1f, Timestamp = 0.02 };
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_stroke_push_samples_with_angle(engine, &s2, 1, out _));
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_stroke_end(engine));

            // Write snap1 and attempt to mark rev1 saved -> must stay dirty because rev2 > rev1!
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_doc_write_recovery(snap1, tempPath));
            Assert.IsTrue(File.Exists(tempPath));
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_doc_mark_saved_revision(engine, rev1));
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_doc_get_info(engine, out var info2));
            Assert.AreNotEqual(rev1, info2.Revision);
            Assert.AreEqual((byte)1, info2.IsDirty, "Stale revision must not clear dirty flag after concurrent edit.");

            // Fresh capture at rev2 + write + mark_saved_revision(rev2) -> clears dirty!
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_doc_capture_save_snapshot(engine, out nint snap2, out ulong rev2));
            Assert.AreEqual(info2.Revision, rev2);
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_doc_write_recovery(snap2, tempPath));
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_doc_mark_saved_revision(engine, rev2));
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_doc_get_info(engine, out var info3));
            Assert.AreEqual((byte)0, info3.IsDirty, "Matching revision must clear dirty flag.");

            // Verify inkstone_doc_snapshot_free works cleanly on a non-null unconsumed handle
            Assert.AreEqual(InkStatus.Ok, InkStoneNative.inkstone_doc_capture_save_snapshot(engine, out nint snap3, out _));
            Assert.AreNotEqual((nint)0, snap3);
            InkStoneNative.inkstone_doc_snapshot_free(snap3);
        }
        finally
        {
            InkStoneNative.inkstone_engine_destroy(engine);
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }
}
