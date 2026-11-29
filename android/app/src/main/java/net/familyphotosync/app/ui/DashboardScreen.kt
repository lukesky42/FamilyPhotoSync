package net.familyphotosync.app.ui

import android.app.PendingIntent
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import net.familyphotosync.app.media.MediaPermissions
import net.familyphotosync.app.work.SchedulePlanner
import java.text.DateFormat
import java.util.Date

@Composable
fun DashboardScreen(
    viewModel: MainViewModel,
    onStartDelete: (android.content.IntentSender) -> Unit,
    onOpenLog: () -> Unit = {},
) {
    val context = LocalContext.current
    val permissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { viewModel.refresh() }

    Column(
        modifier = Modifier
            .verticalScroll(rememberScrollState())
            .padding(ScreenPadding),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        StatusCard(viewModel)

        if (!MediaPermissions.hasAccess(context)) {
            Card(colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.errorContainer)) {
                Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Photo and video access is required", style = MaterialTheme.typography.titleSmall)
                    Text(
                        "Grant access so the daily backup can read original-quality files from this phone.",
                        style = MaterialTheme.typography.bodySmall,
                    )
                    Button(onClick = { permissionLauncher.launch(MediaPermissions.required()) }) {
                        Text("Grant access")
                    }
                }
            }
        }

        SyncButtons(viewModel)

        BackupProgress(viewModel)

        CleanupCard(viewModel, onStartDelete)

        LastRunCard(viewModel, onOpenLog)
    }
}

@Composable
private fun StatusCard(viewModel: MainViewModel) {
    Card {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Text("Server", style = MaterialTheme.typography.labelMedium)
            val config = viewModel.config

            if (config == null) {
                Text("Not enrolled", style = MaterialTheme.typography.titleMedium)
                Text(
                    "Scan the onboarding QR code from the server's Devices page.",
                    style = MaterialTheme.typography.bodySmall,
                )
            } else {
                Text(config.serverUrl, style = MaterialTheme.typography.titleMedium)
                Text(
                    "Device: ${config.deviceName} · retention ${config.retentionDays} day(s) · " +
                        "keeps newest ${viewModel.localPolicy.keepDays} day(s)",
                    style = MaterialTheme.typography.bodySmall,
                )
            }

            Text(
                "${viewModel.verifiedCount} item(s) confirmed by the server",
                style = MaterialTheme.typography.bodySmall,
            )

            if (config != null) {
                val automatic = config.automaticSyncEnabled && config.schedule.enabled
                Text(
                    if (automatic) {
                        "Automatic backup: ${SchedulePlanner.describe(config.schedule)} (Wi-Fi)"
                    } else if (!config.automaticSyncEnabled) {
                        "Automatic backup off on this phone — manual only"
                    } else {
                        "Automatic backup paused by the server schedule"
                    },
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        }
    }
}

@Composable
private fun SyncButtons(viewModel: MainViewModel) {
    val running = viewModel.syncState is SyncUiState.Running

    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
            Button(
                onClick = { viewModel.syncNow() },
                enabled = !running && viewModel.config != null,
                modifier = Modifier.weight(1f),
            ) {
                Text(if (running) "Backing up…" else "Back up now")
            }

            OutlinedButton(
                onClick = { viewModel.scheduleBackgroundSync() },
                enabled = !running && viewModel.config != null,
            ) {
                Text("Queue")
            }
        }

        if (running) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                OutlinedButton(
                    onClick = { if (viewModel.paused) viewModel.resumeSync() else viewModel.pauseSync() },
                    modifier = Modifier.weight(1f),
                ) {
                    Text(if (viewModel.paused) "Resume" else "Pause")
                }

                Button(
                    onClick = { viewModel.stopSync() },
                    colors = ButtonDefaults.buttonColors(
                        containerColor = MaterialTheme.colorScheme.error,
                        contentColor = MaterialTheme.colorScheme.onError,
                    ),
                    modifier = Modifier.weight(1f),
                ) {
                    Text("Stop")
                }
            }
        }
    }
}

@Composable
private fun BackupProgress(viewModel: MainViewModel) {
    when (val state = viewModel.syncState) {
        is SyncUiState.Running -> {
            val progress = state.progress
            val paused = viewModel.paused
            Card {
                Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        if (!paused) {
                            CircularProgressIndicator(modifier = Modifier.padding(2.dp))
                        }
                        Column {
                            Text(if (paused) "Paused" else progress.phase, style = MaterialTheme.typography.titleSmall)
                            Text(
                                when {
                                    paused -> "Finishing the current item — tap Resume to continue."
                                    else -> progress.currentFile ?: "Preparing"
                                },
                                style = MaterialTheme.typography.bodySmall,
                            )
                        }
                    }

                    if (progress.total > 0) {
                        LinearProgressIndicator(
                            progress = { progress.fraction },
                            modifier = Modifier.fillMaxWidth(),
                        )
                        Text(
                            "${progress.processed} / ${progress.total} · ${progress.uploaded} uploaded · ${progress.failed} failed",
                            style = MaterialTheme.typography.bodySmall,
                        )
                    }
                }
            }
        }

        is SyncUiState.Finished -> {
            val outcome = state.outcome
            Card(
                colors = CardDefaults.cardColors(
                    containerColor = if (outcome.stopped) {
                        MaterialTheme.colorScheme.surfaceVariant
                    } else {
                        MaterialTheme.colorScheme.primaryContainer
                    },
                ),
            ) {
                Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(
                        if (outcome.stopped) "Backup stopped" else "Backup finished",
                        style = MaterialTheme.typography.titleSmall,
                    )
                    Text(SyncUiStateFormatter.describe(outcome), style = MaterialTheme.typography.bodySmall)
                }
            }
        }

        is SyncUiState.Failed -> {
            Card(colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.errorContainer)) {
                Column(Modifier.padding(16.dp)) {
                    Text("Backup failed", style = MaterialTheme.typography.titleSmall)
                    Text(state.message, style = MaterialTheme.typography.bodySmall)
                }
            }
        }

        SyncUiState.Idle -> Unit
    }
}

@Composable
private fun CleanupCard(viewModel: MainViewModel, onStartDelete: (android.content.IntentSender) -> Unit) {
    val policy = viewModel.localPolicy
    Card {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("Local cleanup", style = MaterialTheme.typography.titleSmall)
            Text(
                "${viewModel.deletable.size} verified item(s) are old enough to remove.",
                style = MaterialTheme.typography.bodySmall,
            )
            Text(
                buildString {
                    append("Deleting frees space once the NAS copy is confirmed. Photos and videos from the last ")
                    append("${policy.keepDays} day(s) stay on the phone")
                    if (policy.skipPrefix.isNotEmpty()) {
                        append(" and files starting with '${policy.skipPrefix}' are never deleted")
                    }
                    append(". Android asks for confirmation once for the whole batch.")
                },
                style = MaterialTheme.typography.bodySmall,
            )
            OutlinedButton(
                onClick = {
                    val pending: PendingIntent? = viewModel.deleteVerifiedCopies()
                    pending?.let { onStartDelete(it.intentSender) }
                },
                enabled = viewModel.deletable.isNotEmpty(),
            ) {
                Text("Delete verified copies")
            }
        }
    }
}

@Composable
private fun LastRunCard(viewModel: MainViewModel, onOpenLog: () -> Unit) {
    Card {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text("Last run", style = MaterialTheme.typography.labelMedium)

            if (viewModel.lastRunAtMs == 0L) {
                Text("No backup has run yet on this phone.", style = MaterialTheme.typography.bodySmall)
            } else {
                val formatted = DateFormat.getDateTimeInstance().format(Date(viewModel.lastRunAtMs))
                Text(formatted, style = MaterialTheme.typography.bodyMedium)
                Text(
                    viewModel.lastSummary ?: "—",
                    style = MaterialTheme.typography.bodySmall,
                )
            }

            viewModel.lastError?.let {
                Box(Modifier.fillMaxWidth()) {
                    Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error)
                }
            }

            if (viewModel.logEntries.isNotEmpty()) {
                TextButton(onClick = onOpenLog) {
                    Text("See which files failed (${viewModel.logEntries.size})")
                }
            }
        }
    }
}
