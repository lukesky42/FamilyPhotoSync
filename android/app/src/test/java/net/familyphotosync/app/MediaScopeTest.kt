package net.familyphotosync.app

import net.familyphotosync.app.data.ScanScope
import net.familyphotosync.app.media.MediaScope
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class MediaScopeTest {

    @Test
    fun camera_roll_keeps_dcim_and_ignores_downloads() {
        assertTrue(MediaScope.matches("DCIM/Camera/IMG_0001.jpg", ScanScope.CAMERA_ROLL))
        assertTrue(MediaScope.matches("dcim/100ANDRO/DSC_0001.JPG", ScanScope.CAMERA_ROLL))
        assertTrue(MediaScope.matches("/storage/emulated/0/DCIM/Camera/VID_0001.mp4", ScanScope.CAMERA_ROLL))

        assertFalse(MediaScope.matches("Pictures/WhatsApp/IMG-20240101-WA0001.jpg", ScanScope.CAMERA_ROLL))
        assertFalse(
            MediaScope.matches(
                "Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/IMG-20240101-WA0001.jpg",
                ScanScope.CAMERA_ROLL,
            ),
        )
        assertFalse(MediaScope.matches("Pictures/Screenshots/Screenshot_1.png", ScanScope.CAMERA_ROLL))
        assertFalse(MediaScope.matches("DCIM/Screenshots/Screenshot_1.png", ScanScope.CAMERA_ROLL))
        assertFalse(MediaScope.matches(null, ScanScope.CAMERA_ROLL))
        assertFalse(MediaScope.matches("   ", ScanScope.CAMERA_ROLL))
    }

    @Test
    fun the_screenshot_scope_adds_the_screenshot_folders_only() {
        assertTrue(MediaScope.matches("Pictures/Screenshots/Screenshot_1.png", ScanScope.CAMERA_ROLL_AND_SCREENSHOTS))
        assertTrue(MediaScope.matches("DCIM/Screenshots/Screenshot_1.png", ScanScope.CAMERA_ROLL_AND_SCREENSHOTS))
        assertTrue(
            MediaScope.matches("/storage/emulated/0/DCIM/Screenshots/Screenshot_1.png", ScanScope.CAMERA_ROLL_AND_SCREENSHOTS),
        )
        assertTrue(MediaScope.matches("DCIM/Camera/IMG_0001.jpg", ScanScope.CAMERA_ROLL_AND_SCREENSHOTS))

        assertFalse(MediaScope.matches("Pictures/WhatsApp/IMG-1.jpg", ScanScope.CAMERA_ROLL_AND_SCREENSHOTS))
    }

    @Test
    fun the_everything_scope_behaves_like_the_previous_unfiltered_scan() {
        assertTrue(MediaScope.matches("Pictures/WhatsApp/IMG-1.jpg", ScanScope.ALL_MEDIA))
        assertTrue(MediaScope.matches("Pictures/Screenshots/Screenshot_1.png", ScanScope.ALL_MEDIA))
        assertTrue(MediaScope.matches("Download/file.png", ScanScope.ALL_MEDIA))
        // A missing folder column must not hide files when the user asked for everything.
        assertTrue(MediaScope.matches(null, ScanScope.ALL_MEDIA))
    }
}
