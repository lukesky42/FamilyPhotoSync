package net.familyphotosync.app.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import net.familyphotosync.app.work.SyncScheduler
import java.time.Duration

@Composable
fun SettingsScreen(viewModel: MainViewModel) {
    Column(
        modifier = Modifier
            .verticalScroll(rememberScrollState())
            .padding(ScreenPadding),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text("Backup policy", style = MaterialTheme.typography.titleMedium)

                InfoRow("Device name", viewModel.config?.deviceName ?: "not enrolled")
                InfoRow("Server", viewModel.config?.serverUrl ?: "—")
                InfoRow("Retention", "${viewModel.config?.retentionDays ?: 0} day(s) after server verification")
                InfoRow("Confirmed items", viewModel.verifiedCount.toString())
                InfoRow(
                    "Next automatic run",
                    "in ${formatDelay(SyncScheduler.initialDelayMillis(viewModel.config?.preferredSyncHour ?: 2))}",
                )

                Text(
                    "The daily pass runs over Wi-Fi only and is promoted to a foreground data-sync service, " +
                        "so long 4K video uploads survive the screen turning off.",
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        }

        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
            Button(
                onClick = { viewModel.scheduleBackgroundSync() },
                enabled = viewModel.config != null,
                modifier = Modifier.weight(1f),
            ) {
                Text("Queue background pass")
            }

            OutlinedButton(
                onClick = { viewModel.forgetEnrolment() },
                enabled = viewModel.config != null,
            ) {
                Text("Un-enrol")
            }
        }

        if (viewModel.config != null) {
            Text(
                "Un-enrol removes the server settings and the local sync history, so the next enrolment " +
                    "verifies every file again. Archived files are never touched.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }

        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("About", style = MaterialTheme.typography.titleMedium)
                Text(
                    "FamilyPhotoSync uploads original-quality photos and videos to the household NAS. " +
                        "Files land in {YYYY}/{MM}/{DD}/{device}/ using the EXIF capture date, and duplicates are " +
                        "skipped by SHA-256.",
                    style = MaterialTheme.typography.bodySmall,
                )
                HorizontalDivider()
                Text("Android 8.0 (API 26) or newer", style = MaterialTheme.typography.bodySmall)
            }
        }
    }
}

@Composable
private fun InfoRow(label: String, value: String) {
    Column {
        Text(label, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(value, style = MaterialTheme.typography.bodyMedium)
    }
}

private fun formatDelay(millis: Long): String {
    val duration = Duration.ofMillis(millis.coerceAtLeast(0))
    val hours = duration.toHours()
    val minutes = duration.toMinutes() % 60
    return if (hours > 0) "${hours}h ${minutes}m" else "${minutes}m"
}
