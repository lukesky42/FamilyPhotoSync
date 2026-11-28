package net.familyphotosync.app

import android.app.Application
import net.familyphotosync.app.data.SyncPreferences
import net.familyphotosync.app.work.SyncNotifications
import net.familyphotosync.app.work.SyncScheduler

class FamilyPhotoSyncApp : Application() {

    override fun onCreate() {
        super.onCreate()

        SyncNotifications.ensureChannels(this)

        // Automatic runs stay off until the phone's switch is turned on; this also clears any
        // schedule left behind by an older build.
        SyncScheduler.schedule(this, SyncPreferences(this).config)
    }
}
