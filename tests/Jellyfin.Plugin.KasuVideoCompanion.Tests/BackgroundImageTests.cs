// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Buffers.Binary;
using System.Text;
using Jellyfin.Plugin.KasuVideoCompanion.Community;
using Xunit;

namespace Jellyfin.Plugin.KasuVideoCompanion.Tests;

/// <summary>Members' own background pictures, in memory, which fail when told to.</summary>
public sealed class FakeBackgroundFiles : IBackgroundFiles
{
    public Dictionary<string, byte[]> Files { get; } = [];

    public List<string> Deleted { get; } = [];

    public Exception? Fails { get; set; }

    public void Save(string tag, byte[] content)
    {
        Assert.True(BackgroundImage.ValidTag(tag));
        Files[tag] = Fails is { } e ? throw e : content;
    }

    public byte[]? Read(string tag) => Fails is { } e ? throw e : Files.GetValueOrDefault(tag);

    public void Delete(string tag)
    {
        if (Fails is { } e)
        {
            throw e;
        }

        Deleted.Add(tag);
        Files.Remove(tag);
    }
}

/// <summary>Pictures as their first bytes say they are, built for the tests.</summary>
public static class TestPictures
{
    /// <summary>A PNG's signature and header.</summary>
    public static byte[] Png(int width, int height, int length = 64)
    {
        var bytes = new byte[length];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 }.CopyTo(bytes, 0);
        "IHDR"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), (uint)height);
        return bytes;
    }

    /// <summary>A JPEG with an APP0 segment, then a baseline (or other) frame header.</summary>
    public static byte[] Jpeg(int width, int height, byte frame = 0xC0)
    {
        var bytes = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };
        bytes.AddRange("JFIF\0"u8.ToArray());
        bytes.AddRange(new byte[9]);
        bytes.AddRange([0xFF, 0xFF, frame, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x03]);
        bytes.AddRange(new byte[9]);
        return [.. bytes];
    }

    /// <summary>A WebP whose first chunk is <paramref name="chunk"/>.</summary>
    public static byte[] Webp(string chunk, int width, int height)
    {
        var bytes = new byte[40];
        "RIFF"u8.CopyTo(bytes);
        "WEBP"u8.CopyTo(bytes.AsSpan(8));
        Encoding.ASCII.GetBytes(chunk).CopyTo(bytes, 12);
        switch (chunk)
        {
            case "VP8 ":
                new byte[] { 0x9D, 0x01, 0x2A }.CopyTo(bytes, 23);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), (ushort)width);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), (ushort)height);
                break;
            case "VP8L":
                bytes[20] = 0x2F;
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(21), (uint)((width - 1) | ((height - 1) << 14)));
                break;
            default:
                bytes[24] = (byte)(width - 1);
                bytes[25] = (byte)((width - 1) >> 8);
                bytes[26] = (byte)((width - 1) >> 16);
                bytes[27] = (byte)(height - 1);
                bytes[28] = (byte)((height - 1) >> 8);
                bytes[29] = (byte)((height - 1) >> 16);
                break;
        }

        return bytes;
    }
}

/// <summary>What a background picture may be: its kind and size from its bytes alone.</summary>
public sealed class BackgroundImageTests
{
    [Fact]
    public void A_png_jpeg_or_webp_says_its_size()
    {
        Assert.Equal(new BackgroundShape(BackgroundFormat.Png, 1920, 1080), BackgroundImage.Shape(TestPictures.Png(1920, 1080)));
        Assert.Equal(new BackgroundShape(BackgroundFormat.Jpeg, 2560, 1440), BackgroundImage.Shape(TestPictures.Jpeg(2560, 1440)));
        Assert.Equal(new BackgroundShape(BackgroundFormat.Jpeg, 800, 600), BackgroundImage.Shape(TestPictures.Jpeg(800, 600, frame: 0xC2)));
        Assert.Equal(new BackgroundShape(BackgroundFormat.Webp, 1000, 500), BackgroundImage.Shape(TestPictures.Webp("VP8 ", 1000, 500)));
        Assert.Equal(new BackgroundShape(BackgroundFormat.Webp, 4000, 3000), BackgroundImage.Shape(TestPictures.Webp("VP8L", 4000, 3000)));
        Assert.Equal(new BackgroundShape(BackgroundFormat.Webp, 6000, 4000), BackgroundImage.Shape(TestPictures.Webp("VP8X", 6000, 4000)));
    }

    [Fact]
    public void Anything_else_is_not_a_picture()
    {
        var gif = "GIF89a\x01\x00\x01\x00"u8.ToArray();
        var page = "<!DOCTYPE html><script>alert(1)</script>"u8.ToArray();
        var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray();
        foreach (var bytes in new byte[][] { [], gif, page, svg, TestPictures.Png(10, 10)[..20], TestPictures.Jpeg(10, 10)[..12], TestPictures.Webp("VP8?", 10, 10) })
        {
            Assert.Null(BackgroundImage.Shape(bytes));
        }

        // A JPEG whose image data comes before any frame header.
        Assert.Null(BackgroundImage.Shape([0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x08, 0, 0, 0, 0, 0, 0]));

        // A table (DHT) isn't a frame header: it is skipped, and no frame follows.
        Assert.Null(BackgroundImage.Shape(TestPictures.Jpeg(10, 10, frame: 0xC4)));
    }

    [Fact]
    public void Too_wide_too_tall_too_many_pixels_or_too_heavy_is_not_allowed()
    {
        Assert.NotNull(BackgroundImage.Allowed(TestPictures.Png(8192, 4000)));
        Assert.Null(BackgroundImage.Allowed(TestPictures.Png(8193, 100)));
        Assert.Null(BackgroundImage.Allowed(TestPictures.Png(100, 8193)));
        Assert.Null(BackgroundImage.Allowed(TestPictures.Png(8000, 8000)));
        Assert.Null(BackgroundImage.Allowed(TestPictures.Png(0, 100)));
        Assert.Null(BackgroundImage.Allowed(TestPictures.Jpeg(0, 0)));
        Assert.NotNull(BackgroundImage.Allowed(TestPictures.Png(100, 100, BackgroundImage.MaxBytes)));
        Assert.Null(BackgroundImage.Allowed(TestPictures.Png(100, 100, BackgroundImage.MaxBytes + 1)));
    }

    [Fact]
    public void Its_media_type_comes_from_its_kind()
    {
        Assert.Equal("image/jpeg", BackgroundImage.ContentType(BackgroundFormat.Jpeg));
        Assert.Equal("image/png", BackgroundImage.ContentType(BackgroundFormat.Png));
        Assert.Equal("image/webp", BackgroundImage.ContentType(BackgroundFormat.Webp));
    }

    [Fact]
    public void A_tag_is_32_random_hexadecimal_digits_and_nothing_else_names_a_file()
    {
        var one = BackgroundImage.NewTag();
        Assert.True(BackgroundImage.ValidTag(one));
        Assert.NotEqual(one, BackgroundImage.NewTag());
        foreach (var bad in new[] { null, string.Empty, "../profiles.json", one.ToUpperInvariant(), one[..31], one + "0", one[..31] + "/" })
        {
            Assert.False(BackgroundImage.ValidTag(bad));
        }

        Assert.Throws<ArgumentException>(() => new BackgroundFiles(Path.GetTempPath()).Read("../profiles.json"));
    }

    [Fact]
    public void Files_are_kept_read_and_deleted_by_tag()
    {
        var folder = Path.Combine(Path.GetTempPath(), "kv-backgrounds-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = new BackgroundFiles(folder);
            var tag = BackgroundImage.NewTag();
            Assert.Null(files.Read(tag));
            files.Save(tag, [1, 2, 3]);
            Assert.Equal([1, 2, 3], files.Read(tag));
            Assert.True(File.Exists(Path.Combine(folder, BackgroundFiles.FolderName, tag)));
            files.Delete(tag);
            files.Delete(tag);
            Assert.Null(files.Read(tag));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
