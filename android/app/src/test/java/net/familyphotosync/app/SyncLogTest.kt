package net.familyphotosync.app

import net.familyphotosync.app.data.SyncLogCodec
import net.familyphotosync.app.data.SyncLogEntry
import net.familyphotosync.app.data.SyncLogKind
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class SyncLogTest {

    private fun failure(atMs: Long, name: String, message: String = "HTTP 503 Service Unavailable", status: Int = 503) =
        SyncLogEntry(
            atMs = atMs,
            kind = SyncLogKind.Failure,
            fileName = name,
            sizeBytes = 1024,
            statusCode = status,
            message = message,
        )

    @Test
    fun entries_survive_a_json_round_trip() {
        val entries = listOf(
            failure(1_000, "IMG_0001.jpg"),
            SyncLogEntry(atMs = 2_000, kind = SyncLogKind.RunError, message = "The share is not writable."),
        )

        val restored = SyncLogCodec.decode(SyncLogCodec.encode(entries))

        assertEquals(entries, restored)
    }

    @Test
    fun a_missing_or_corrupt_value_decodes_to_an_empty_log() {
        assertTrue(SyncLogCodec.decode(null).isEmpty())
        assertTrue(SyncLogCodec.decode("").isEmpty())
        assertTrue(SyncLogCodec.decode("{not json").isEmpty())
    }

    @Test
    fun repeated_failures_of_the_same_file_collapse_into_one_line() {
        val first = SyncLogCodec.append(emptyList(), listOf(failure(1_000, "VID_0002.mp4")))
        val second = SyncLogCodec.append(first, listOf(failure(5_000, "VID_0002.mp4")))

        assertEquals(1, second.size)
        assertEquals(2, second.first().count)
        assertEquals(5_000, second.first().atMs)
    }

    @Test
    fun a_different_reason_keeps_a_separate_line() {
        val entries = SyncLogCodec.append(
            listOf(failure(1_000, "IMG_0001.jpg", message = "HTTP 503", status = 503)),
            listOf(failure(2_000, "IMG_0001.jpg", message = "HTTP 422 hash mismatch", status = 422)),
        )

        assertEquals(2, entries.size)
        assertEquals(422, entries.first().statusCode)
    }

    @Test
    fun newest_entries_come_first_and_the_log_is_capped() {
        val entries = (1..300).map { failure(it.toLong(), "file-$it.jpg") }

        val stored = SyncLogCodec.append(emptyList(), entries)

        assertEquals(SyncLogCodec.MaxEntries, stored.size)
        assertEquals("file-300.jpg", stored.first().fileName)
        assertEquals("file-101.jpg", stored.last().fileName)
    }

    @Test
    fun capping_keeps_new_entries_when_the_log_is_already_full() {
        val existing = (1..SyncLogCodec.MaxEntries).map { failure(it.toLong(), "old-$it.jpg") }

        val updated = SyncLogCodec.append(existing, listOf(failure(9_000, "new.jpg")))

        assertEquals(SyncLogCodec.MaxEntries, updated.size)
        assertEquals("new.jpg", updated.first().fileName)
    }

    @Test
    fun the_copy_dump_lists_the_file_size_status_and_attempts() {
        val entries = SyncLogCodec.append(
            emptyList(),
            listOf(failure(1_000, "IMG_0001.jpg", message = "HTTP 503 Service Unavailable"), failure(2_000, "IMG_0001.jpg", message = "HTTP 503 Service Unavailable")),
        )

        val text = SyncLogCodec.dump(entries) { "T" }

        assertTrue(text.contains("IMG_0001.jpg"))
        assertTrue(text.contains("1024 bytes"))
        assertTrue(text.contains("HTTP 503"))
        assertTrue(text.contains("x2"))
    }

    @Test
    fun run_level_errors_are_labelled_instead_of_naming_a_file() {
        val entry = SyncLogEntry(atMs = 10, kind = SyncLogKind.RunError, message = "Photo and video access is required.")

        assertTrue(SyncLogCodec.dump(listOf(entry)) { "T" }.contains("(whole backup pass)"))
    }
}
