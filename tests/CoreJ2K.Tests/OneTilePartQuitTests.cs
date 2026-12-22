// Copyright (c) 2026 Sjofn LLC.
// Licensed under the BSD 3-Clause License.

using System;
using System.Linq;
using CoreJ2K.j2k.util;
using CoreJ2K.Util;
using Xunit;

namespace CoreJ2K.Tests
{
    /// <summary>
    /// The decoder's 'one_tp' option asks it to decode only the first tile-part of each tile (ISO/IEC 15444-1
    /// pinfo entry in <see cref="J2kImage"/>'s decoder parameter table), the same way '-l_quit'/'-m_quit' limit
    /// how much of each code-block is decoded. It was declared and fed into the <see cref="ParameterList"/> by
    /// <see cref="Configuration.J2KDecoderConfiguration"/>'s <c>DecodeOnlyFirstTilePart</c>, but nothing in
    /// <c>FileBitstreamReaderAgent</c> ever read it back: the tile-part reading loop had a dead <c>maxTP</c>
    /// counter ("If maximum 1 tile part per tile specified") that was decremented but never checked.
    /// </summary>
    public class OneTilePartQuitTests
    {
        private static int[] MakeComponent(int width, int height)
        {
            var rnd = new Random(7);
            var comp = new int[width * height];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    comp[y * width + x] = Math.Clamp(128 + (int)(80 * Math.Sin(x / 5.0) * Math.Cos(y / 6.0)) + rnd.Next(-10, 11), 0, 255) - 128;
            return comp;
        }

        /// <summary>Encodes a lossless, multi-tile image with one packet per tile-part, so every tile has several tile-parts.</summary>
        private static byte[] EncodeManyTilePartsPerTile(int[] comp, int width, int height)
        {
            var pl = J2kImage.GetDefaultEncoderParameterList();
            pl["file_format"] = "off";
            pl["lossless"] = "on";
            pl["tiles"] = "32 32"; // 4 tiles over a 64x64 image
            pl["tile_parts"] = "1"; // one packet per tile-part: with 5 (default) decomposition levels, 6 tile-parts per tile
            var source = new InterleavedImageSource(width, height, 1, 8, new[] { false }, new[] { comp });
            return J2kImage.ToBytes(source, null, pl)!;
        }

        private static int[] Decode(byte[] data, bool oneTp)
        {
            var pl = new ParameterList(J2kImage.GetDefaultDecoderParameterList());
            pl["one_tp"] = oneTp ? "on" : "off";
            var image = J2kImage.FromBytes(data, pl);
            return image.GetComponent(0).Select(v => v - 128).ToArray();
        }

        [Fact]
        public void OneTp_StopsAfterTheFirstTilePartOfEachTile_SoTheImageIsNotFullyDecoded()
        {
            const int width = 64, height = 64;
            var comp = MakeComponent(width, height);
            var data = EncodeManyTilePartsPerTile(comp, width, height);

            var full = Decode(data, oneTp: false);
            var limited = Decode(data, oneTp: true);

            // Without the limit, the lossless stream decodes exactly.
            Assert.True(full.SequenceEqual(comp), "a full decode of a lossless stream must reproduce the encoded image exactly");

            // With it, only the first (lowest-resolution) packet of each tile was read, so the decode is missing
            // data the full one has: it must differ from both the full decode and the original image.
            Assert.False(limited.SequenceEqual(full), "'one_tp' must not read every tile-part: the limited decode came out identical to the full one");
        }

        [Fact]
        public void OneTp_HasNoEffect_WhenEveryTileAlreadyHasOnlyOneTilePart()
        {
            // Without 'tile_parts' forcing a split, each tile is already a single tile-part, so limiting to the
            // first tile-part changes nothing.
            const int width = 48, height = 48;
            var comp = MakeComponent(width, height);
            var pl = J2kImage.GetDefaultEncoderParameterList();
            pl["file_format"] = "off";
            pl["lossless"] = "on";
            pl["tiles"] = "24 24";
            var source = new InterleavedImageSource(width, height, 1, 8, new[] { false }, new[] { comp });
            var data = J2kImage.ToBytes(source, null, pl)!;

            var full = Decode(data, oneTp: false);
            var limited = Decode(data, oneTp: true);

            Assert.True(full.SequenceEqual(comp));
            Assert.True(limited.SequenceEqual(full), "with one tile-part per tile already, 'one_tp' must decode the same image");
        }
    }
}
