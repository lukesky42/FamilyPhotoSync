package net.familyphotosync.app.ui

import net.familyphotosync.app.sync.SyncOutcome

object SyncUiStateFormatter {

    fun describe(outcome: SyncOutcome): String = buildString {
        if (outcome.stopped && outcome.summary.isNotBlank()) {
            append(outcome.summary)
            return@buildString
        }

        append("${outcome.uploaded} uploaded · ${outcome.duplicated} already archived")
        if (outcome.failed > 0) append(" · ${outcome.failed} failed")
        if (outcome.scanned > 0) append(" · ${outcome.scanned} scanned")
        if (outcome.deletableItems.isNotEmpty()) {
            append("\n${outcome.deletableItems.size} local file(s) can now be removed.")
        }
    }
}
