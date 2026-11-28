package net.familyphotosync.app

import android.app.Application
import net.familyphotosync.app.data.SyncPreferences
import net.familyphotosync.app.work.SyncNotifications
import net.familyphotosync.app.work.SyncScheduler

class FamilyPhotoSyncApp : Application() {

    override fun onCreate() {
        super.onCreate()

        SyncNotifications.ensureChannels(this)

        val config = SyncPreferences(this).config
        if (config != null) {
            SyncScheduler.schedule(this, config.preferredSyncHour)
        }
    }
}
