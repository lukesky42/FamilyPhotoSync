# Keep kotlinx.serialization generated serializers.
-keepclassmembers class ** {
    *** Companion;
}
-keepclasseswithmembers class ** {
    kotlinx.serialization.KSerializer serializer(...);
}
-keep,includedescriptorclasses class net.familyphotosync.app.**$$serializer { *; }
-keepclassmembers class net.familyphotosync.app.** {
    *** Companion;
}
