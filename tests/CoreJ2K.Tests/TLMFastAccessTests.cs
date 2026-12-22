// Copyright (c) 2026 Sjofn LLC.
// Licensed under the BSD 3-Clause License.

using System;
using System.Linq;
using System.IO;
using CoreJ2K.j2k.codestream;
using CoreJ2K.j2k.codestream.reader;
using CoreJ2K.j2k.util;
using CoreJ2K.Util;
using Xunit;

namespace CoreJ2K.Tests
{
    /// <summary>
    /// Tests for TLM (Tile-part Lengths) marker fast random tile access: that <see cref="FileBitstreamReaderAgent.SupportsFastTileAccess"/>
    /// reflects whether a codestream actually carries TLM markers, and that <see cref="FileBitstreamReaderAgent.SeekToTile"/>/<see cref="FileBitstreamReaderAgent.SetTile"/>
    /// land on the tile that was asked for - using codestreams built in memory with <see cref="J2kImage.ToBytes(j2k.image.BlkImgDataSrc,ParameterList)"/>,
    /// not file fixtures that do not exist in this repository (every test here used to silently no-op when
    /// <c>TestData/*.jp2</c> was missing, which it always was).
    /// </summary>
    public class TLMFastAccessTests
    {
        private static int[] MakeComponent(int width, int height, int seed)
        {
            var rnd = new Random(seed);
            var comp = new int[width * height];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    comp[y * width + x] = Math.Clamp(128 + (int)(70 * Math.Sin(x / 9.0) * Math.Cos(y / 7.0)) + rnd.Next(-15, 16), 0, 255) - 128;
            return comp;
        }

        private static byte[] Encode(int[] comp, int width, int height, Action<ParameterList> configure)
        {
            var pl = J2kImage.GetDefaultEncoderParameterList();
            pl["file_format"] = "off";
            pl["lossless"] = "on";
            configure(pl);
            var source = new InterleavedImageSource(width, height, 1, 8, new[] { false }, new[] { comp });
            return J2kImage.ToBytes(source, null, pl)!;
        }

        /// <summary>
        /// Helper method to create a FileBitstreamReaderAgent from a raw codestream (no JP2 wrapper) stream,
        /// the same way J2kImage's own decode chain builds one.
        /// </summary>
        private static FileBitstreamReaderAgent CreateBitstreamReader(Stream stream, ParameterList? pl = null)
        {
            var inStream = new ISRandomAccessIO(stream);
            // FileBitstreamReaderAgent's constructor needs pl.DefaultParameterList set, which only the
            // ParameterList(ParameterList) constructor does - J2kImage.GetDefaultDecoderParameterList()'s own
            // result does not have it set.
            pl ??= new ParameterList(J2kImage.GetDefaultDecoderParameterList());
            var hi = new HeaderInfo();
            var hd = new HeaderDecoder(inStream, pl, hi);
            var breader = BitstreamReaderAgent.createInstance(inStream, hd, pl, hd.DecoderSpecs, false, hi);
            return (FileBitstreamReaderAgent)breader;
        }

        [Fact]
        public void SupportsFastTileAccess_IsFalse_WithoutTlmMarkers()
        {
            var comp = MakeComponent(200, 160, 1);
            var data = Encode(comp, 200, 160, pl => { pl["tiles"] = "50 40"; });

            using var stream = new MemoryStream(data);
            var decoder = CreateBitstreamReader(stream);

            Assert.False(decoder.SupportsFastTileAccess());
        }

        [Fact]
        public void SupportsFastTileAccess_IsTrue_WithTlmMarkers()
        {
            var comp = MakeComponent(200, 160, 2);
            var data = Encode(comp, 200, 160, pl => { pl["tiles"] = "50 40"; pl["Htlm"] = "on"; });

            using var stream = new MemoryStream(data);
            var decoder = CreateBitstreamReader(stream);

            Assert.True(decoder.SupportsFastTileAccess());
        }

        /// <summary>A 5x4 grid of tiles, with or without a TLM marker.</summary>
        private static byte[] EncodeGrid(int[] comp, bool tlm) =>
            Encode(comp, 200, 160, pl =>
            {
                pl["tiles"] = "40 40"; // 5 columns x 4 rows = 20 tiles
                if (tlm) pl["Htlm"] = "on";
            });

        [Theory]
        [InlineData(0)]  // first tile
        [InlineData(1)]  // second column, still row 0
        [InlineData(10)] // middle, second row
        [InlineData(19)] // last tile
        public void SeekToTile_WithTlm_ReportsTheFastPath_AndLandsOnTheRequestedTile(int tileIndex)
        {
            var comp = MakeComponent(200, 160, 3);
            var data = EncodeGrid(comp, tlm: true);

            using var stream = new MemoryStream(data);
            var decoder = CreateBitstreamReader(stream);
            Assert.True(decoder.SupportsFastTileAccess());

            Assert.True(decoder.SeekToTile(tileIndex), $"tile {tileIndex}: a codestream with Htlm=on should seek via the TLM fast path");
            Assert.Equal(tileIndex, decoder.TileIdx);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(10)]
        [InlineData(19)]
        public void SeekToTile_WithoutTlm_ReportsTheSequentialPath_ButStillLandsOnTheRequestedTile(int tileIndex)
        {
            var comp = MakeComponent(200, 160, 4);
            var data = EncodeGrid(comp, tlm: false);

            using var stream = new MemoryStream(data);
            var decoder = CreateBitstreamReader(stream);
            Assert.False(decoder.SupportsFastTileAccess());

            Assert.False(decoder.SeekToTile(tileIndex), $"tile {tileIndex}: without TLM, SeekToTile must report the sequential path, not a fast one it never took");
            Assert.Equal(tileIndex, decoder.TileIdx);
        }

        [Fact]
        public void SeekToTile_InvalidIndex_ThrowsOutOfRange()
        {
            var comp = MakeComponent(200, 160, 5);
            var data = EncodeGrid(comp, tlm: true);

            using var stream = new MemoryStream(data);
            var decoder = CreateBitstreamReader(stream);
            var numTiles = decoder.GetNumTiles();
            Assert.Equal(20, numTiles);

            Assert.Throws<ArgumentOutOfRangeException>(() => decoder.SeekToTile(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => decoder.SeekToTile(numTiles));
        }

        [Fact]
        public void SetTile_JumpingNonSequentially_LandsOnTheRequestedTileEveryTime()
        {
            // The point of TLM access is not having to visit tiles in order: jump around and check each lands
            // where it says it will, not just the next one after wherever decoding already was.
            var comp = MakeComponent(200, 160, 6);
            var data = EncodeGrid(comp, tlm: true);

            using var stream = new MemoryStream(data);
            var decoder = CreateBitstreamReader(stream);

            // 5 columns x 4 rows; visit them out of order, including backwards jumps.
            var visits = new (int X, int Y)[] { (3, 2), (0, 0), (4, 3), (1, 1), (4, 0), (0, 3), (2, 2) };
            foreach (var (x, y) in visits)
            {
                decoder.SetTile(x, y);
                Assert.Equal(y * 5 + x, decoder.TileIdx);
            }
        }

        [Fact]
        public void SeekToTile_OverManyTiles_InRandomOrder_AlwaysLandsOnTheRequestedTile()
        {
            var comp = MakeComponent(400, 400, 7);
            var data = Encode(comp, 400, 400, pl => { pl["tiles"] = "20 20"; pl["Htlm"] = "on"; }); // 400 tiles

            using var stream = new MemoryStream(data);
            var decoder = CreateBitstreamReader(stream);
            Assert.True(decoder.SupportsFastTileAccess());

            var numTiles = decoder.GetNumTiles();
            Assert.Equal(400, numTiles);

            var rnd = new Random(42);
            for (var i = 0; i < 25; i++)
            {
                var tile = rnd.Next(numTiles);
                Assert.True(decoder.SeekToTile(tile), $"tile {tile} of {numTiles}: should use the TLM fast path");
                Assert.Equal(tile, decoder.TileIdx);
            }
        }

        /// <summary>
        /// SeekToTile must report whether SetTile actually used the TLM fast path, not merely whether it was
        /// eligible to try: with parsing turned off (isTruncMode), SetTile's TLM branch is gated off entirely
        /// and it always takes the sequential path, even though TLM data is present and valid.
        /// </summary>
        [Fact]
        public void SeekToTile_ReportsSequentialPath_WhenTruncationModePreventsTheFastPath()
        {
            var rnd = new Random(17);
            var comps = new[] { Enumerable.Range(0, 260 * 200).Select(_ => rnd.Next(256) - 128).ToArray() };
            var pl = J2kImage.GetDefaultEncoderParameterList();
            pl["file_format"] = "off";
            pl["lossless"] = "on";
            pl["tiles"] = "100 90"; // 3x3 = 9 tiles
            pl["Htlm"] = "on";
            var source = new InterleavedImageSource(260, 200, 1, 8, new[] { false }, comps);
            var data = J2kImage.ToBytes(source, pl);

            // A ParameterList needs a DefaultParameterList backing it (as GetDefaultDecoderParameterList()'s
            // own result does not) for FileBitstreamReaderAgent's constructor to accept it.
            var decPl = new ParameterList(J2kImage.GetDefaultDecoderParameterList());
            decPl["parsing"] = "off"; // isTruncMode = true; the TLM branch in SetTile is skipped entirely
            using var stream = new MemoryStream(data);
            var decoder = CreateBitstreamReader(stream, decPl);

            Assert.True(decoder.SupportsFastTileAccess(), "the codestream was written with Htlm=on");
            Assert.False(decoder.SeekToTile(4), "parsing=off forces the sequential path in SetTile; SeekToTile must say so");
        }
    }
}
