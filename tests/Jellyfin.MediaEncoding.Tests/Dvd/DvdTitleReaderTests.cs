using System;
using System.Buffers.Binary;
using MediaBrowser.MediaEncoding.Dvd;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Dvd
{
    public class DvdTitleReaderTests
    {
        private const int Sector = 2048;

        [Fact]
        public void ReadVobRanges_MergesCellsOfSameVob()
        {
            var ifo = CreateIfo((1, 0, 9), (1, 10, 19), (2, 20, 29));

            Assert.Equal([(0L, 20L * Sector), (20L * Sector, 30L * Sector)], DvdTitleReader.ReadVobRanges(ifo));
        }

        [Fact]
        public void ReadVobRanges_UnsortedCells_AreSorted()
        {
            var ifo = CreateIfo((2, 20, 29), (1, 0, 19));

            Assert.Equal([(0L, 20L * Sector), (20L * Sector, 30L * Sector)], DvdTitleReader.ReadVobRanges(ifo));
        }

        [Fact]
        public void ReadVobRanges_InterleavedVobs_ReturnsEmpty()
        {
            Assert.Empty(DvdTitleReader.ReadVobRanges(CreateIfo((1, 0, 9), (2, 10, 19), (1, 20, 29))));
        }

        [Fact]
        public void ReadVobRanges_OverlappingCells_ReturnsEmpty()
        {
            Assert.Empty(DvdTitleReader.ReadVobRanges(CreateIfo((1, 0, 10), (2, 10, 19))));
        }

        [Fact]
        public void ReadVobRanges_InvalidFile_ReturnsEmpty()
        {
            var ifo = CreateIfo((1, 0, 9));

            Assert.Empty(DvdTitleReader.ReadVobRanges([]));
            Assert.Empty(DvdTitleReader.ReadVobRanges(new byte[ifo.Length]));
            Assert.Empty(DvdTitleReader.ReadVobRanges(ifo.AsSpan(0, ifo.Length - 1)));
            Assert.Empty(DvdTitleReader.ReadVobRanges(ifo.AsSpan(0, Sector)));
        }

        [Theory]
        [InlineData("/dvd_1/VTS_01_2.VOB", "/dvd_1/VTS_01")]
        [InlineData("/dvd_1/movie.VOB", "/dvd_1/movie")]
        public void GetTitlePath_ReturnsPathWithoutPart(string path, string expected)
        {
            Assert.Equal(expected, DvdTitleReader.GetTitlePath(path));
        }

        [Fact]
        public void GetInputs_RangeAcrossFiles_IsJoined()
        {
            var result = DvdTitleReader.GetInputs([("/d/VTS_01_1.VOB", 100), ("/d/VTS_01_2.VOB", 50)], [(0, 120), (120, 150)]);

            Assert.Equal(
                [
                    "concat:/d/VTS_01_1.VOB|subfile,,start,0,end,20,,:/d/VTS_01_2.VOB",
                    "concat:subfile,,start,20,end,50,,:/d/VTS_01_2.VOB"
                ],
                result);
        }

        [Fact]
        public void GetInputs_SingleFile_IsUsedAsIs()
        {
            Assert.Equal(["/d/VTS_01_1.VOB"], DvdTitleReader.GetInputs([("/d/VTS_01_1.VOB", 100)], [(0, 100)]));
        }

        [Fact]
        public void GetInputs_RangeBeyondFiles_IsIgnored()
        {
            var result = DvdTitleReader.GetInputs([("/d/VTS_01_1.VOB", 100)], [(0, 60), (60, 120), (120, 150)]);

            Assert.Equal(
                [
                    "concat:subfile,,start,0,end,60,,:/d/VTS_01_1.VOB",
                    "concat:subfile,,start,60,end,100,,:/d/VTS_01_1.VOB"
                ],
                result);
        }

        private static byte[] CreateIfo(params (ushort VobId, uint Start, uint End)[] cells)
        {
            var tableSize = 8 + (cells.Length * 12);
            var ifo = new byte[Sector + tableSize];
            "DVDVIDEO-VTS"u8.CopyTo(ifo);
            BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(0xE0), 1);

            var table = ifo.AsSpan(Sector);
            BinaryPrimitives.WriteUInt32BigEndian(table[4..], (uint)tableSize - 1);
            for (var i = 0; i < cells.Length; i++)
            {
                var cell = table[(8 + (i * 12))..];
                BinaryPrimitives.WriteUInt16BigEndian(cell, cells[i].VobId);
                BinaryPrimitives.WriteUInt32BigEndian(cell[4..], cells[i].Start);
                BinaryPrimitives.WriteUInt32BigEndian(cell[8..], cells[i].End);
            }

            return ifo;
        }
    }
}
