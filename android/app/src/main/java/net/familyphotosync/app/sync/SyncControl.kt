package net.familyphotosync.app.sync

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference

/** Thrown out of [SyncEngine.run] when the user stops a pass from the app. */
class SyncStoppedException : CancellationException("Backup stopped by the user.")

/**
 * Pause/stop switches shared between the UI and one running pass.
 *
 * Stop is immediate: the in-flight upload is aborted (`Call.cancel()`) and the pass returns as
 * soon as its item-level handler notices the flag. Pause is cooperative and takes effect at the
 * next item boundary, so a half-sent file is never left behind for a later retry to trip over.
 */
class SyncControl {

    private val paused = AtomicBoolean(false)
    private val stopped = AtomicBoolean(false)
    private val gate = AtomicReference<CompletableDeferred<Unit>>(CompletableDeferred<Unit>())
    private val stopListeners = ConcurrentHashMap.newKeySet<() -> Unit>()

    val isPaused: Boolean get() = paused.get()

    val isStopped: Boolean get() = stopped.get()

    fun pause() {
        if (!stopped.get()) paused.set(true)
    }

    fun resume() {
        paused.set(false)
        // Complete the gate the pass is waiting on and leave a fresh, still-closed one behind.
        gate.getAndSet(CompletableDeferred<Unit>()).complete(Unit)
    }

    fun stop() {
        stopped.set(true)
        resume()

        val listeners = stopListeners.toList()
        stopListeners.clear()
        listeners.forEach { listener -> runCatching { listener() } }
    }

    /** Suspends while paused; throws [SyncStoppedException] once the pass has been stopped. */
    suspend fun checkpoint() {
        while (true) {
            if (stopped.get()) throw SyncStoppedException()
            if (!paused.get()) return
            gate.get().await()
        }
    }

    /**
     * Runs [block] so that [stop] aborts it (an in-flight upload cancels its socket) instead of
     * waiting for it to finish, and turns that cancellation into [SyncStoppedException].
     */
    suspend fun <T> cancellable(block: suspend () -> T): T = coroutineScope {
        val worker = async(start = CoroutineStart.UNDISPATCHED) { block() }
        val registration = onStop { worker.cancel() }

        try {
            worker.await()
        } catch (ex: CancellationException) {
            if (isStopped) throw SyncStoppedException() else throw ex
        } finally {
            registration.close()
        }
    }

    private fun onStop(listener: () -> Unit): AutoCloseable {
        if (stopped.get()) {
            listener()
            return AutoCloseable { }
        }

        stopListeners.add(listener)
        // Covers a stop() that landed between the check above and the add.
        if (stopped.get() && stopListeners.remove(listener)) listener()

        return AutoCloseable { stopListeners.remove(listener) }
    }
}
