// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>Where <see cref="RequestStore"/> keeps its bytes. The tests use one that fails when told to.</summary>
public interface IRequestFile
{
    /// <summary>Everything saved, or null if nothing ever was.</summary>
    /// <returns>The bytes.</returns>
    byte[]? Read();

    /// <summary>Saves <paramref name="content"/> in place of what was there. When this throws, the old content stays.</summary>
    /// <param name="content">What to save.</param>
    void Replace(byte[] content);
}

/// <summary>
/// A file replaced whole: written beside itself, flushed to the disk, then moved over the old one.
/// Only the server's own user may read it where the system has such a thing (it says who asked
/// for what), from the moment it is made.
/// </summary>
public sealed class RequestFile : IRequestFile
{
    private readonly string _path;

    /// <summary>Names the file; nothing is made until it is first saved.</summary>
    /// <param name="path">Its path.</param>
    public RequestFile(string path) => _path = path;

    /// <summary>Deletes what is saved at <paramref name="path"/>, and what a crash left beside it.</summary>
    /// <param name="path">The file's path.</param>
    public static void Delete(string path)
    {
        File.Delete(path);
        File.Delete(path + ".tmp");
    }

    /// <inheritdoc />
    public byte[]? Read()
    {
        // Asked of the file itself: File.Exists also answers false for one that may not be read.
        try
        {
            return File.ReadAllBytes(_path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void Replace(byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temporary = _path + ".tmp";

        // A leftover keeps the rights it was made with, so it is never written into.
        File.Delete(temporary);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temporary, options))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, _path, overwrite: true);
    }
}
