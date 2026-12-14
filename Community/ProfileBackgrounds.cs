// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Buffers.Binary;
using System.Security.Cryptography;
using Jellyfin.Plugin.KasuVideoCompanion.Requests;

namespace Jellyfin.Plugin.KasuVideoCompanion.Community;

/// <summary>The kinds of picture a profile's background may be.</summary>
public enum BackgroundFormat
{
    /// <summary>A JPEG.</summary>
    Jpeg,

    /// <summary>A PNG.</summary>
    Png,

    /// <summary>A WebP.</summary>
    Webp,
}

/// <summary>A picture's kind and size, read from its first bytes.</summary>
/// <param name="Format">Its kind.</param>
/// <param name="Width">Its width in pixels.</param>
/// <param name="Height">Its height in pixels.</param>
public sealed record BackgroundShape(BackgroundFormat Format, int Width, int Height);

/// <summary>A member's own background, as it is served.</summary>
/// <param name="Content">The picture's bytes, as they were sent.</param>
/// <param name="ContentType">Its media type, from what its bytes are (never from what was said of them).</param>
/// <param name="Tag">Its tag: a new one for every picture, so it may be kept as long as it is asked for by it.</param>
public sealed record ProfileBackground(byte[] Content, string ContentType, string Tag);

/// <summary>
/// The rules of a member's own background picture: a JPEG, a PNG or a WebP of at most
/// <see cref="MaxBytes"/>, no wider or taller than <see cref="MaxSide"/> pixels and no larger than
/// <see cref="MaxPixels"/>. Its kind and size come from its bytes, never from what the request says
/// it is. KasuVideo sends a JPEG it made itself, of 2560 pixels at most.
/// </summary>
public static class BackgroundImage
{
    /// <summary>The most a picture may weigh: 9 MB (the owner, 2026-12-14).</summary>
    public const int MaxBytes = 9 * 1024 * 1024;

    /// <summary>The widest or tallest a picture may be.</summary>
    public const int MaxSide = 8192;

    /// <summary>The most pixels a picture may have, so none takes too much memory to show.</summary>
    public const long MaxPixels = 40_000_000;

    /// <summary>A new tag: 32 random hexadecimal digits, the picture's file name too.</summary>
    /// <returns>The tag.</returns>
    public static string NewTag() => RandomNumberGenerator.GetHexString(32, lowercase: true);

    /// <summary>Whether <paramref name="tag"/> is one <see cref="NewTag"/> could have made: nothing else names a file.</summary>
    /// <param name="tag">The tag.</param>
    /// <returns>True when it is.</returns>
    public static bool ValidTag(string? tag) =>
        tag is { Length: 32 } && tag.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>The media type of a picture of <paramref name="format"/>.</summary>
    /// <param name="format">Its kind.</param>
    /// <returns>The media type.</returns>
    public static string ContentType(BackgroundFormat format) => format switch
    {
        BackgroundFormat.Jpeg => "image/jpeg",
        BackgroundFormat.Png => "image/png",
        _ => "image/webp",
    };

    /// <summary>What <paramref name="content"/> is, when it is a picture the rules allow.</summary>
    /// <param name="content">The bytes.</param>
    /// <returns>Its kind and size, or null when it isn't one, or is too big.</returns>
    public static BackgroundShape? Allowed(ReadOnlySpan<byte> content) =>
        content.Length is > 0 and <= MaxBytes
        && Shape(content) is { } shape
        && shape.Width is > 0 and <= MaxSide
        && shape.Height is > 0 and <= MaxSide
        && (long)shape.Width * shape.Height <= MaxPixels
            ? shape
            : null;

    /// <summary>The kind and size <paramref name="content"/>'s header says, or null for anything else.</summary>
    /// <param name="content">The bytes.</param>
    /// <returns>The shape, or null.</returns>
    public static BackgroundShape? Shape(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return Jpeg(content);
        }

        if (content.Length >= 24 && content.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])
            && content.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return Of(BackgroundFormat.Png, BinaryPrimitives.ReadUInt32BigEndian(content[16..]), BinaryPrimitives.ReadUInt32BigEndian(content[20..]));
        }

        if (content.Length >= 30 && content.StartsWith("RIFF"u8) && content.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return Webp(content);
        }

        return null;
    }

    private static BackgroundShape? Of(BackgroundFormat format, long width, long height) =>
        width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue ? new(format, (int)width, (int)height) : null;

    /// <summary>A JPEG's size, from its first frame header; null when one isn't found before the image data.</summary>
    private static BackgroundShape? Jpeg(ReadOnlySpan<byte> content)
    {
        var at = 2;
        while (at + 3 < content.Length)
        {
            if (content[at] != 0xFF)
            {
                return null;
            }

            var marker = content[at + 1];
            if (marker == 0xFF)
            {
                // Fill bytes before a marker.
                at++;
                continue;
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                // Markers without a length.
                at += 2;
                continue;
            }

            if (marker is 0xD9 or 0xDA)
            {
                // The end, or the image data, before a frame header.
                return null;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(content[(at + 2)..]);
            if (length < 2)
            {
                return null;
            }

            // Every start of frame but DHT (C4), JPG (C8) and DAC (CC).
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return at + 9 > content.Length || length < 7 ? null
                    : Of(BackgroundFormat.Jpeg, BinaryPrimitives.ReadUInt16BigEndian(content[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(content[(at + 5)..]));
            }

            at += 2 + length;
        }

        return null;
    }

    /// <summary>A WebP's size, from its first chunk: lossy (VP8), lossless (VP8L) or extended (VP8X).</summary>
    private static BackgroundShape? Webp(ReadOnlySpan<byte> content)
    {
        var chunk = content.Slice(12, 4);
        if (chunk.SequenceEqual("VP8 "u8))
        {
            return content.Slice(23, 3).SequenceEqual((ReadOnlySpan<byte>)[0x9D, 0x01, 0x2A])
                ? Of(BackgroundFormat.Webp, BinaryPrimitives.ReadUInt16LittleEndian(content[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(content[28..]) & 0x3FFF)
                : null;
        }

        if (chunk.SequenceEqual("VP8L"u8))
        {
            if (content[20] != 0x2F)
            {
                return null;
            }

            var bits = BinaryPrimitives.ReadUInt32LittleEndian(content[21..]);
            return Of(BackgroundFormat.Webp, 1 + (bits & 0x3FFF), 1 + ((bits >> 14) & 0x3FFF));
        }

        if (chunk.SequenceEqual("VP8X"u8))
        {
            static long Read24(ReadOnlySpan<byte> b) => b[0] | (b[1] << 8) | (b[2] << 16);
            return Of(BackgroundFormat.Webp, 1 + Read24(content[24..]), 1 + Read24(content[27..]));
        }

        return null;
    }
}

/// <summary>Where members' own backgrounds are kept: one file each, named by its tag.</summary>
public interface IBackgroundFiles
{
    /// <summary>Keeps <paramref name="content"/> as the picture <paramref name="tag"/>.</summary>
    /// <param name="tag">Its tag (<see cref="BackgroundImage.ValidTag"/>).</param>
    /// <param name="content">The bytes.</param>
    /// <exception cref="IOException">It couldn't be kept.</exception>
    void Save(string tag, byte[] content);

    /// <summary>The picture <paramref name="tag"/>, or null when it isn't there.</summary>
    /// <param name="tag">Its tag.</param>
    /// <returns>The bytes, or null.</returns>
    /// <exception cref="IOException">It couldn't be read.</exception>
    byte[]? Read(string tag);

    /// <summary>Deletes the picture <paramref name="tag"/>; not there counts as deleted.</summary>
    /// <param name="tag">Its tag.</param>
    /// <exception cref="IOException">It couldn't be deleted.</exception>
    void Delete(string tag);
}

/// <summary>
/// Members' own backgrounds in the plugin's data folder (<c>profile-backgrounds/</c>), each written
/// whole and readable by the server's own user alone, as the other files the companion keeps.
/// </summary>
public sealed class BackgroundFiles : IBackgroundFiles
{
    /// <summary>The folder's name in the plugin's data folder.</summary>
    public const string FolderName = "profile-backgrounds";

    private readonly string _folder;

    /// <summary>Names the folder; nothing is made until a picture is first kept.</summary>
    /// <param name="dataFolder">The plugin's data folder.</param>
    public BackgroundFiles(string dataFolder) => _folder = Path.Combine(dataFolder, FolderName);

    /// <inheritdoc />
    public void Save(string tag, byte[] content) => new RequestFile(PathOf(tag)).Replace(content);

    /// <inheritdoc />
    public byte[]? Read(string tag) => new RequestFile(PathOf(tag)).Read();

    /// <inheritdoc />
    public void Delete(string tag) => RequestFile.Delete(PathOf(tag));

    private string PathOf(string tag) =>
        BackgroundImage.ValidTag(tag) ? Path.Combine(_folder, tag) : throw new ArgumentException("Not a background's tag.", nameof(tag));
}
