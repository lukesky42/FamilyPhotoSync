package net.familyphotosync.app.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.unit.dp
import net.familyphotosync.app.data.SyncLogCodec
import net.familyphotosync.app.data.SyncLogEntry
import net.familyphotosync.app.data.SyncLogKind
import java.text.DateFormat
import java.util.Date
import java.util.Locale

/**
 * Upload log: which files still failed, why, and how often — the phone-side counterpart of the
 * server's Activity page.
 */
@Composable
fun LogScreen(viewModel: MainViewModel) {
    val entries = viewModel.logEntries
    val clipboard = LocalClipboardManager.current

    Column(
        modifier = Modifier
            .verticalScroll(rememberScrollState())
            .padding(ScreenPadding),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("Upload log", style = MaterialTheme.typography.titleMedium)

                Text(
                    if (entries.isEmpty()) {
                        "No upload failure recorded. Every file the app tried to back up was accepted by the server."
                    } else {
                        "${entries.count { it.kind == SyncLogKind.Failure }} file(s) failed, " +
                            "${entries.count { it.kind == SyncLogKind.RunError }} backup pass(es) stopped early. " +
                            "Newest first, last ${SyncLogCodec.MaxEntries} kept."
                    },
                    style = MaterialTheme.typography.bodySmall,
                )

                viewModel.lastSummary?.let {
                    Text("Last run: $it", style = MaterialTheme.typography.bodySmall)
                }

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                    OutlinedButton(
                        onClick = {
                            clipboard.setText(
                                AnnotatedString(viewModel.logText { timestamp(it) }),
                            )
                        },
                        enabled = entries.isNotEmpty(),
                    ) {
                        Text("Copy")
                    }

                    OutlinedButton(onClick = { viewModel.clearLog() }, enabled = entries.isNotEmpty()) {
                        Text("Clear")
                    }
                }

                Text(
                    "Failed files stay unverified on the phone, so the next pass retries them. " +
                        "The server keeps the detailed request log on its Activity page.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }

        if (entries.isEmpty()) {
            Card {
                Column(Modifier.padding(16.dp)) {
                    Text(
                        "Nothing to show yet. Failures appear here after a backup pass, including automatic ones.",
                        style = MaterialTheme.typography.bodySmall,
                    )
                }
            }
        } else {
            entries.forEach { entry -> LogEntryCard(entry) }
        }
    }
}

@Composable
private fun LogEntryCard(entry: SyncLogEntry) {
    val isRunError = entry.kind == SyncLogKind.RunError

    Card(
        colors = CardDefaults.cardColors(
            containerColor = if (isRunError) {
                MaterialTheme.colorScheme.errorContainer
            } else {
                MaterialTheme.colorScheme.surfaceVariant
            },
        ),
    ) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                Text(
                    entry.fileName ?: "Backup pass stopped",
                    style = MaterialTheme.typography.titleSmall,
                    modifier = Modifier.weight(1f),
                )
                if (entry.count > 1) {
                    Text("×${entry.count}", style = MaterialTheme.typography.labelMedium)
                }
            }

            Text(
                buildString {
                    append(timestamp(entry.atMs))
                    if (isRunError) append(" · whole pass")
                    if (entry.sizeBytes > 0) append(" · ").append(formatBytes(entry.sizeBytes))
                    if (entry.statusCode > 0) append(" · HTTP ").append(entry.statusCode)
                },
                style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )

            Text(entry.message, style = MaterialTheme.typography.bodySmall)
        }
    }
}

private fun timestamp(ms: Long): String = DateFormat.getDateTimeInstance().format(Date(ms))

private fun formatBytes(bytes: Long): String {
    if (bytes < 1024) return "$bytes B"
    val units = listOf("KB", "MB", "GB", "TB")
    var value = bytes.toDouble() / 1024
    var unit = 0
    while (value >= 1024 && unit < units.lastIndex) {
        value /= 1024
        unit++
    }

    return if (value >= 10) "${value.toInt()} ${units[unit]}" else String.format(Locale.getDefault(), "%.1f %s", value, units[unit])
}
