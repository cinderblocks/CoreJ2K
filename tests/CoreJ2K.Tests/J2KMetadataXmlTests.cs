// Copyright (c) 2025 Sjofn LLC.
// Licensed under the BSD 3-Clause License.

using System;
using System.Linq;
using CoreJ2K.j2k.fileformat.metadata;
using Xunit;

namespace CoreJ2K.Tests
{
    /// <summary>
    /// Tests for the JPEG 2000 Part 14 (JPXML) XML representation of <see cref="J2KMetadata"/>.
    /// </summary>
    public class J2KMetadataXmlTests
    {
        [Fact]
        public void RoundTrip_BasicTextMetadata_Preserved()
        {
            var md = new J2KMetadata();
            md.AddComment("Hello world", "en");
            md.AddComment("Bonjour", "fr");
            md.AddXml("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"></x:xmpmeta>");
            md.AddIntellectualPropertyRights("(c) 2025 ACME Corp.");
            md.AddLabel("Front cover");
            md.IntellectualPropertyBoxes.Add(new IntellectualPropertyBox { Text = "Patent pending" });

            var xml = J2KMetadataXml.ToXml(md);
            Assert.Contains("J2KMetadata", xml);

            var rt = J2KMetadataXml.FromXml(xml);
            Assert.Equal(2, rt.Comments.Count);
            Assert.Equal("Hello world", rt.Comments[0].Text);
            Assert.Equal("fr", rt.Comments[1].Language);
            Assert.Single(rt.XmlBoxes);
            Assert.Contains("xmpmeta", rt.XmlBoxes[0].XmlContent);
            Assert.Single(rt.IntellectualPropertyRights);
            Assert.Equal("(c) 2025 ACME Corp.", rt.IntellectualPropertyRights[0].GetText());
            Assert.Single(rt.Labels);
            Assert.Equal("Front cover", rt.Labels[0].GetLabel());
            Assert.Single(rt.IntellectualPropertyBoxes);
            Assert.Equal("Patent pending", rt.IntellectualPropertyBoxes[0].GetText());
        }

        [Fact]
        public void RoundTrip_BinaryUuidAndIpr_Preserved()
        {
            var md = new J2KMetadata();
            var guid = Guid.NewGuid();
            md.AddUuid(guid, new byte[] { 1, 2, 3, 4, 5 });
            md.IntellectualPropertyRights.Add(new JprBox { RawData = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF } });

            var xml = J2KMetadataXml.ToXml(md);
            var rt = J2KMetadataXml.FromXml(xml);

            Assert.Single(rt.UuidBoxes);
            Assert.Equal(guid, rt.UuidBoxes[0].Uuid);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, rt.UuidBoxes[0].Data);

            Assert.Single(rt.IntellectualPropertyRights);
            Assert.True(rt.IntellectualPropertyRights[0].IsBinary);
            Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, rt.IntellectualPropertyRights[0].RawData);
        }

        [Fact]
        public void ToXml_ResolutionAndUuidInfo_Emitted()
        {
            var md = new J2KMetadata();
            md.SetResolutionDpi(300.0, 300.0, isCapture: true);
            md.SetUuidInfo(new System.Collections.Generic.List<Guid> { Guid.NewGuid() },
                "https://example.com", urlVersion: 0, urlFlags: 1);

            var xml = J2KMetadataXml.ToXml(md);
            Assert.Contains("Resolution", xml);
            Assert.Contains("captureHorizontalDpi", xml);
            Assert.Contains("UuidInfo", xml);
            Assert.Contains("https://example.com", xml);

            var rt = J2KMetadataXml.FromXml(xml);
            Assert.NotNull(rt.Resolution);
            Assert.True(rt.Resolution!.HasCaptureResolution);
            Assert.NotNull(rt.UuidInfo);
            Assert.Equal("https://example.com", rt.UuidInfo!.Url);
            Assert.Single(rt.UuidInfo.UuidList);
        }

        [Fact]
        public void RoundTrip_ReaderRequirementsPaletteChannelsMappingRegistrationAndIcc_Preserved()
        {
            // These seven sections were written by ToXml but never read back by FromXml: the serializer's
            // own doc comment promises "metadata ... round-trips cleanly through FromXml", which was false
            // for all of them (and Palette didn't even write its entries, only the structural fields).
            var md = new J2KMetadata();

            md.ReaderRequirements = new ReaderRequirementsBox { IsJp2Compatible = true };
            md.ReaderRequirements.StandardFeatures.Add(ReaderRequirementsBox.FEATURE_LOSSLESS);
            var vendorFeature = Guid.NewGuid();
            md.ReaderRequirements.VendorFeatures.Add(vendorFeature);

            md.SetPalette(2, 3, new short[] { 7, 7, 7 }, new[] { new[] { 10, 20, 30 }, new[] { 40, 50, 60 } });

            md.SetIccProfile(new byte[] { 1, 2, 3, 4, 5 });

            md.ChannelDefinitions = new ChannelDefinitionData();
            md.ChannelDefinitions.AddChannel(0, ChannelType.Color, 1);
            md.ChannelDefinitions.AddOpacityChannel(1);

            md.ComponentMapping = new ComponentMappingData();
            md.ComponentMapping.AddMapping(0, mappingType: 1, paletteColumn: 2);

            md.SetComponentRegistration(2, new[] { 100, 200 }, new[] { 300, 400 });

            var xml = J2KMetadataXml.ToXml(md);
            var rt = J2KMetadataXml.FromXml(xml);

            Assert.NotNull(rt.ReaderRequirements);
            Assert.True(rt.ReaderRequirements!.IsJp2Compatible);
            Assert.Contains(ReaderRequirementsBox.FEATURE_LOSSLESS, rt.ReaderRequirements.StandardFeatures);
            Assert.Contains(vendorFeature, rt.ReaderRequirements.VendorFeatures);

            Assert.NotNull(rt.Palette);
            Assert.Equal(2, rt.Palette!.NumEntries);
            Assert.Equal(3, rt.Palette.NumColumns);
            Assert.Equal(new short[] { 7, 7, 7 }, rt.Palette.BitDepths);
            Assert.Equal(new[] { 10, 20, 30 }, rt.Palette.Entries![0]);
            Assert.Equal(new[] { 40, 50, 60 }, rt.Palette.Entries[1]);

            Assert.NotNull(rt.IccProfile);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, rt.IccProfile!.ProfileBytes);

            Assert.NotNull(rt.ChannelDefinitions);
            Assert.Equal(2, rt.ChannelDefinitions!.Channels.Count);
            Assert.Equal(ChannelType.Color, rt.ChannelDefinitions.Channels[0].ChannelType);
            Assert.Equal(1, rt.ChannelDefinitions.Channels[0].Association);
            Assert.Equal(ChannelType.Opacity, rt.ChannelDefinitions.Channels[1].ChannelType);

            Assert.NotNull(rt.ComponentMapping);
            var mapping = Assert.Single(rt.ComponentMapping!.Mappings);
            Assert.Equal((ushort)0, mapping.ComponentIndex);
            Assert.Equal((byte)1, mapping.MappingType);
            Assert.Equal((byte)2, mapping.PaletteColumn);

            Assert.NotNull(rt.ComponentRegistration);
            Assert.Equal(2, rt.ComponentRegistration!.NumComponents);
            Assert.Equal(100, rt.ComponentRegistration.GetHorizontalOffset(0));
            Assert.Equal(300, rt.ComponentRegistration.GetVerticalOffset(0));
            Assert.Equal(200, rt.ComponentRegistration.GetHorizontalOffset(1));
            Assert.Equal(400, rt.ComponentRegistration.GetVerticalOffset(1));
        }

        [Fact]
        public void FromXml_RejectsInvalidRoot()
        {
            Assert.Throws<System.IO.InvalidDataException>(() =>
                J2KMetadataXml.FromXml("<NotJ2K xmlns=\"urn:iso:std:iso-iec:15444:-14\"/>"));
        }

        [Fact]
        public void FixedConstant_IntellectualPropertyBoxIsJp2i()
        {
            // ISO/IEC 15444-1 §I.7.3: Intellectual Property box type = 'jp2i' (0x6A703269).
            Assert.Equal(0x6a703269, CoreJ2K.j2k.fileformat.FileFormatBoxes.INTELLECTUAL_PROPERTY_BOX);
        }
    }
}
