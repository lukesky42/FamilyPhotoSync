namespace FamilyPhotoSync.Core.Options;

/// <summary>
/// Public gallery behaviour: how long a scan of the share is reused and which archive folders are
/// left out of the browse.
/// </summary>
public sealed class GalleryOptions
{
    public const string SectionName = "Gallery";

    /// <summary>
    /// Seconds a scan of the archive stays valid. <c>0</c> disables the scan cache and re-reads the
    /// share on every request (only useful for testing).
    /// </summary>
    public int CacheSeconds { get; set; } = 300;

    /// <summary>
    /// Target subfolders under <c>{yyyy}/{MM}</c> the gallery ignores completely: they are not
    /// enumerated, not counted and not offered as a filter. A day prefix
    /// (<c>2015/12/LucaPhone</c>) is accepted and normalised to <c>LucaPhone</c>; excluding a folder
    /// also hides everything below it.
    /// </summary>
    public List<string> ExcludedFolders { get; set; } = [];
}
