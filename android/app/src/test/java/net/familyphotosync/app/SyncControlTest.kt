package net.familyphotosync.app

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import net.familyphotosync.app.sync.SyncControl
import net.familyphotosync.app.sync.SyncStoppedException
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test

class SyncControlTest {

    @Test(timeout = 5_000)
    fun a_paused_pass_waits_until_it_is_resumed() = runBlocking {
        val control = SyncControl()
        control.pause()

        val job = launch(start = CoroutineStart.UNDISPATCHED) { control.checkpoint() }
        assertFalse(job.isCompleted)

        control.resume()
        job.join()

        assertTrue(job.isCompleted)
        assertFalse(control.isPaused)
    }

    @Test(timeout = 5_000)
    fun a_pass_can_be_paused_again_after_resuming() = runBlocking {
        val control = SyncControl()

        control.pause()
        var job = launch(start = CoroutineStart.UNDISPATCHED) { control.checkpoint() }
        assertFalse(job.isCompleted)
        control.resume()
        job.join()

        control.pause()
        job = launch(start = CoroutineStart.UNDISPATCHED) { control.checkpoint() }
        assertFalse(job.isCompleted)
        control.resume()
        job.join()

        assertTrue(job.isCompleted)
    }

    @Test(timeout = 5_000)
    fun stopping_a_paused_pass_ends_it_without_resuming() = runBlocking {
        val control = SyncControl()
        control.pause()
        control.stop()

        try {
            control.checkpoint()
            fail("A stopped pass must not continue.")
        } catch (expected: SyncStoppedException) {
            assertTrue(control.isStopped)
        }
    }

    @Test(timeout = 5_000)
    fun stopping_a_running_pass_is_seen_at_the_next_checkpoint() = runBlocking {
        val control = SyncControl()
        control.checkpoint()

        control.stop()

        try {
            control.checkpoint()
            fail("A stopped pass must not continue.")
        } catch (expected: SyncStoppedException) {
            assertTrue(control.isStopped)
        }
    }

    @Test(timeout = 5_000)
    fun stopping_aborts_work_that_is_still_running() = runBlocking {
        val control = SyncControl()
        val started = CompletableDeferred<Unit>()
        var caught: Throwable? = null

        val job = launch(start = CoroutineStart.UNDISPATCHED) {
            try {
                control.cancellable {
                    started.complete(Unit)
                    awaitCancellation()
                }
            } catch (ex: SyncStoppedException) {
                caught = ex
            }
        }

        started.await()
        control.stop()
        job.join()

        assertTrue(caught is SyncStoppedException)
        assertTrue(control.isStopped)
    }

    @Test(timeout = 5_000)
    fun work_that_finishes_before_the_stop_is_returned_normally() = runBlocking {
        val control = SyncControl()

        val value = control.cancellable { 42 }

        assertEquals(42, value)
        assertFalse(control.isStopped)
    }
}
