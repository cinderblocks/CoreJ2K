// Copyright (c) 2026 Sjofn LLC.
// Licensed under the BSD 3-Clause License.

using System;
using System.IO;
using System.Linq;
using CoreJ2K.j2k.codestream;
using CoreJ2K.j2k.codestream.reader;
using CoreJ2K.j2k.util;
using CoreJ2K.Util;
using Xunit;

namespace CoreJ2K.Tests
{
    /// <summary>
    /// Integration tests for <see cref="PktDecoder"/>'s PLT (packet length marker) fast path: that
    /// <see cref="PktDecoder.SupportsFastPacketAccess"/> reflects real PLT data parsed from a codestream, and
    /// that the PLT-aware code-block offset calculation in <c>readPktBody</c> (ISO/IEC 15444-1 A.7.4) decodes
    /// to the same image as the non-PLT path, rather than merely printing what the fast path is supposed to do.
    /// </summary>
    public class PktDecoderPLTIntegrationTests
    {
        private static int[] MakeComponent(int width, int height, int seed)
        {
            var rnd = new Random(seed);
            var comp = new int[width * height];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    comp[y * width + x] = Math.Clamp(128 + (int)(70 * Math.Sin(x / 6.0) * Math.Cos(y / 8.0)) + rnd.Next(-15, 16), 0, 255) - 128;
            return comp;
        }

        private static byte[] Encode(int[] comp, int width, int height, Action<ParameterList> configure)
        {
            var pl = J2kImage.GetDefaultEncoderParameterList();
            pl["file_format"] = "off";
            configure(pl);
            var source = new InterleavedImageSource(width, height, 1, 8, new[] { false }, new[] { comp });
            return J2kImage.ToBytes(source, null, pl)!;
        }

        /// <summary>Builds a real FileBitstreamReaderAgent, the same way J2kImage's own decode chain does, so its
        /// (public) <c>pktDec</c> is the actual PktDecoder a decode would use, not a stand-in.</summary>
        private static FileBitstreamReaderAgent CreateBitstreamReader(Stream stream)
        {
            var inStream = new ISRandomAccessIO(stream);
            // FileBitstreamReaderAgent's constructor needs pl.DefaultParameterList set, which only the
            // ParameterList(ParameterList) constructor does.
            var pl = new ParameterList(J2kImage.GetDefaultDecoderParameterList());
            var hi = new HeaderInfo();
            var hd = new HeaderDecoder(inStream, pl, hi);
            var breader = BitstreamReaderAgent.createInstance(inStream, hd, pl, hd.DecoderSpecs, false, hi);
            return (FileBitstreamReaderAgent)breader;
        }

        [Fact]
        public void SupportsFastPacketAccess_IsTrue_WhenTheCodestreamCarriesPltMarkers()
        {
            var comp = MakeComponent(80, 64, 1);
            var data = Encode(comp, 80, 64, pl => { pl["lossless"] = "on"; pl["Hplt"] = "on"; });

            using var stream = new MemoryStream(data);
            var decoder = CreateBitstreamReader(stream);

            // usePLTFastPath only reflects a specific tile's real PLT data once PktDecoder.restart() has run
            // for it, which SetTile does as part of reading that tile's packets - the same as a real decode.
            decoder.SetTile(0, 0);

            Assert.True(decoder.pktDec.SupportsFastPacketAccess(), "PktDecoder's own PLT data came from a real Hplt=on codestream");
        }

        [Fact]
        public void SupportsFastPacketAccess_IsFalse_WithoutPltMarkers()
        {
            var comp = MakeComponent(80, 64, 2);
            var data = Encode(comp, 80, 64, pl => { pl["lossless"] = "on"; });

            using var stream = new MemoryStream(data);
            var decoder = CreateBitstreamReader(stream);
            decoder.SetTile(0, 0);

            Assert.False(decoder.pktDec.SupportsFastPacketAccess());
        }

        public static TheoryData<string, int> Scenarios() => new TheoryData<string, int>
        {
            { "lossless, single tile", 1 },
            { "lossless, several tiles", 1 },
            { "lossy, several layers", 1 },
            { "lossless, several tiles, multithreaded", 4 },
        };

        private static byte[] EncodeScenario(string name, int[] comp, int width, int height, bool plt)
        {
            return Encode(comp, width, height, pl =>
            {
                switch (name)
                {
                    case "lossless, single tile": pl["lossless"] = "on"; break;
                    case "lossless, several tiles": pl["lossless"] = "on"; pl["tiles"] = "40 32"; break;
                    case "lossy, several layers": pl["lossless"] = "off"; pl["rate"] = "2.5"; pl["Alayers"] = "0.2 +4 2.5"; break;
                    case "lossless, several tiles, multithreaded": pl["lossless"] = "on"; pl["tiles"] = "40 32"; break;
                }
                if (plt) pl["Hplt"] = "on";
            });
        }

        /// <summary>
        /// The only difference between these two streams is the PLT marker: one makes PktDecoder's constructor
        /// set <c>usePLTFastPath</c> and take the code-block offset branch that trusts the already-parsed packet
        /// length instead of deriving it, the other does not. Both must decode to the same image.
        /// </summary>
        [Theory]
        [MemberData(nameof(Scenarios))]
        public void DecodingWithPlt_ProducesTheSameImage_AsWithoutIt(string scenario, int threads)
        {
            var comp = MakeComponent(160, 128, 3);
            var withPlt = EncodeScenario(scenario, comp, 160, 128, plt: true);
            var withoutPlt = EncodeScenario(scenario, comp, 160, 128, plt: false);

            var decodePl = J2kImage.GetDefaultDecoderParameterList();
            decodePl["threads"] = threads.ToString();

            var a = J2kImage.FromBytes(withPlt, decodePl);
            var b = J2kImage.FromBytes(withoutPlt, decodePl);

            Assert.True(a.GetComponent(0).SequenceEqual(b.GetComponent(0)),
                $"{scenario}: PktDecoder's PLT-aware code-block offset path decoded differently than the non-PLT path");

            // Lossy coding does not reproduce the source exactly; only a lossless scenario can be checked against it.
            if (scenario.StartsWith("lossless"))
            {
                Assert.True(a.GetComponent(0).Select(v => v - 128).SequenceEqual(comp),
                    $"{scenario}: the PLT-enabled decode is not the encoded image");
            }
        }
    }
}
