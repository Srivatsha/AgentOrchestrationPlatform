// File: ZipDefenceTests.cs
// Purpose: TF-C04 (ZipPreScan) and TF-C05 (CountingEntryStream) tests with hostile zips built byte by byte: entry floods, lying counts, directory outside the file,
// unsupported methods, encryption bits, zip64, bad names, duplicate and case-colliding names, declared totals and ratios, honest and lying bombs, lying small
// and large sizes in central and local headers, running totals, data descriptors, the ratio floor and the deadline inside a read.
using System.Buffers.Binary;
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Tests;

public class ZipDefenceTests
{
    private static string ScanCode(byte[] zip)
    {
        var ex = Assert.Throws<TableReadException>(() => ZipPreScan.Scan(zip));
        return ex.Code;
    }

    [Fact]
    public void EntryFlood_1001_RefusedBeforeZipArchive_WithSmallAllocation()
    {
        var zip = HostileFixtures.Get("EntryFlood1001");
        long before = GC.GetAllocatedBytesForCurrentThread();
        string code = ScanCode(zip);
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(TableReadCodes.FileUnsafe, code);
        Assert.True(delta < 8 * 1024 * 1024, "allocated " + delta);
    }

    [Fact]
    public void EntryFlood_250k_RefusedWithSmallAllocation()
    {
        var zip = HostileFixtures.Get("EntryFlood250k");
        long before = GC.GetAllocatedBytesForCurrentThread();
        string code = ScanCode(zip);
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(TableReadCodes.FileUnsafe, code);
        Assert.True(delta < 8 * 1024 * 1024, "allocated " + delta);
        Assert.Equal(TableReadCodes.FileUnsafe, T.Read(zip).Failure!.Code);
    }

    [Fact]
    public void Exactly1000Entries_AreScanned()
    {
        Assert.Equal(1000, ZipPreScan.Scan(HostileFixtures.EntryFlood(1000)).Count);
    }

    [Fact]
    public void LyingEocdCount_Refused_BothWays()
    {
        var z = new RawZipBuilder().AddStored("a", new byte[] { 1 }).AddStored("b", new byte[] { 2 }).AddStored("c", new byte[] { 3 });
        Assert.Equal(TableReadCodes.FileInvalid, ScanCode(z.Build(countOverride: 2)));
        Assert.Equal(TableReadCodes.FileInvalid, ScanCode(z.Build(countOverride: 5)));
    }

    [Fact]
    public void CentralDirectoryOutsideFile_Invalid()
    {
        var zip = new RawZipBuilder().AddStored("a", new byte[] { 1 }).Build();
        int eocd = zip.Length - 22;
        BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(eocd + 16), 0x00FFFFFF);
        Assert.Equal(TableReadCodes.FileInvalid, ScanCode(zip));
    }

    [Fact]
    public void NoEocd_And_TooShort_Invalid()
    {
        Assert.Equal(TableReadCodes.FileInvalid, ScanCode(new byte[] { 0x50, 0x4B, 3, 4, 0, 0, 0, 0 }));
        Assert.Equal(TableReadCodes.FileInvalid, ScanCode(new byte[100]));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(12)]
    [InlineData(14)]
    public void UnsupportedMethods_Deflate64AndOthers_AreInvalid(int method)
    {
        var zip = new RawZipBuilder().Add(new RawZipBuilder.Entry { Name = "a", Data = new byte[] { 1 }, Method = method, CentralCompressed = 1, CentralUncompressed = 1, LocalCompressed = 1, LocalUncompressed = 1 }).Build();
        Assert.Equal(TableReadCodes.FileInvalid, ScanCode(zip));
    }

    [Theory]
    [InlineData(0x0001)]
    [InlineData(0x0040)]
    [InlineData(0x0041)]
    public void EncryptedBit0_And_StrongBit6_AreEncrypted(int flags)
    {
        var zip = new RawZipBuilder().Add(new RawZipBuilder.Entry { Name = "a", Data = new byte[] { 1 }, Flags = (ushort)flags, CentralCompressed = 1, CentralUncompressed = 1, LocalCompressed = 1, LocalUncompressed = 1 }).Build();
        Assert.Equal(TableReadCodes.FileEncrypted, ScanCode(zip));
        Assert.Equal(TableReadCodes.FileEncrypted, T.Read(zip).Failure!.Code);
    }

    [Fact]
    public void Zip64_Eocd_And_ExtraFields_AreReadAndCapped()
    {
        var ok = new RawZipBuilder();
        ok.Add(new RawZipBuilder.Entry { Name = "a", Data = new byte[] { 1, 2 }, Method = 0, CentralCompressed = 2, CentralUncompressed = 2, LocalCompressed = 2, LocalUncompressed = 2, Zip64Central = true });
        var entries = ZipPreScan.Scan(ok.Build(zip64Eocd: true));
        Assert.Single(entries);
        Assert.Equal(2, entries[0].UncompressedSize);

        var huge = new RawZipBuilder();
        huge.Add(new RawZipBuilder.Entry { Name = "a", Data = new byte[] { 1, 2 }, Method = 0, CentralCompressed = 2, CentralUncompressed = 5UL * 1024 * 1024 * 1024, LocalCompressed = 2, LocalUncompressed = 2, Zip64Central = true });
        Assert.Equal(TableReadCodes.FileUnsafe, ScanCode(huge.Build(zip64Eocd: true)));
    }

    [Fact]
    public void Zip64_Eocd_WithHugeEntryCount_IsUnsafe()
    {
        var z = new RawZipBuilder().AddStored("a", new byte[] { 1 });
        Assert.Equal(TableReadCodes.FileUnsafe, ScanCode(z.Build(countOverride: 100_000, zip64Eocd: true)));
    }

    [Theory]
    [InlineData("../evil.xml")]
    [InlineData("a/../../evil.xml")]
    [InlineData("a/..")]
    [InlineData("/abs/evil.xml")]
    [InlineData("C:/evil.xml")]
    [InlineData("C:evil.xml")]
    [InlineData("a\\b.xml")]
    [InlineData("a/./b.xml")]
    [InlineData("a//b.xml")]
    [InlineData("a:b")]
    public void BadNames_Traversal_Absolute_Drive_Backslash_DotSegments_AreUnsafe(string name)
    {
        var zip = new RawZipBuilder().AddStored(name, new byte[] { 1 }).Build();
        Assert.Equal(TableReadCodes.FileUnsafe, ScanCode(zip));
    }

    [Fact]
    public void BadNames_Nul_Control_Empty_TooLong_AreUnsafe()
    {
        foreach (string name in new[] { "a" + (char)0 + "b", "a" + (char)1 + "b", "a" + (char)0x7F, new string('a', 261) })
            Assert.Equal(TableReadCodes.FileUnsafe, ScanCode(new RawZipBuilder().AddStored(name, new byte[] { 1 }).Build()));
        Assert.Equal(TableReadCodes.FileUnsafe, ScanCode(new RawZipBuilder().AddStored("", new byte[] { 1 }).Build()));
        Assert.Equal(260, ZipPreScan.Scan(new RawZipBuilder().AddStored(new string('a', 260), new byte[] { 1 }).Build())[0].Name.Length);
    }

    [Fact]
    public void DuplicateAndCaseCollidingNames_AreUnsafe()
    {
        var dup = new RawZipBuilder().AddStored("xl/a.xml", new byte[] { 1 }).AddStored("xl/a.xml", new byte[] { 2 }).Build();
        var collide = new RawZipBuilder().AddStored("xl/a.xml", new byte[] { 1 }).AddStored("XL/A.XML", new byte[] { 2 }).Build();
        Assert.Equal(TableReadCodes.FileUnsafe, ScanCode(dup));
        Assert.Equal(TableReadCodes.FileUnsafe, ScanCode(collide));
        Assert.Equal(TableReadCodes.FileUnsafe, T.Read(collide).Failure!.Code);
    }

    [Fact]
    public void DeclaredTotal_And_Ratio_AreCapped()
    {
        var big = new byte[500_000];
        new System.Random(7).NextBytes(big);
        var total = new RawZipBuilder();
        for (int i = 0; i < 2; i++)
            total.Add(new RawZipBuilder.Entry { Name = "p" + i, Data = big, Method = 0, CentralCompressed = (ulong)big.Length, CentralUncompressed = 40UL * 1024 * 1024, LocalCompressed = (ulong)big.Length, LocalUncompressed = (ulong)big.Length });
        Assert.Equal(TableReadCodes.FileUnsafe, ScanCode(total.Build()));

        var single = new RawZipBuilder().Add(new RawZipBuilder.Entry { Name = "p", Data = big.AsSpan(0, 1000).ToArray(), Method = 0, CentralCompressed = 1000, CentralUncompressed = 2UL * 1024 * 1024, LocalCompressed = 1000, LocalUncompressed = 1000 });
        Assert.Equal(TableReadCodes.FileUnsafe, ScanCode(single.Build()));

        var over = new RawZipBuilder().Add(new RawZipBuilder.Entry { Name = "p", Data = new byte[10], Method = 0, CentralCompressed = 10, CentralUncompressed = 70UL * 1024 * 1024, LocalCompressed = 10, LocalUncompressed = 10 });
        Assert.Equal(TableReadCodes.FileUnsafe, ScanCode(over.Build()));
    }

    [Fact]
    public void SmallDeclaredRatio_BelowTheFloor_IsNotRefusedByThePreScan()
    {
        var zip = new RawZipBuilder().Add(new RawZipBuilder.Entry { Name = "p", Data = new byte[10], Method = 8, CentralCompressed = 10, CentralUncompressed = 50_000, LocalCompressed = 10, LocalUncompressed = 50_000 }).Build();
        Assert.Single(ZipPreScan.Scan(zip));
    }

    // ---- CountingEntryStream (TF-C05) ----

    private static CountingEntryStream OpenFirst(byte[] zip, long cap, ZipReadBudget? budget = null, CancellationToken ct = default)
    {
        // The pre-scan would refuse lying headers, so build the entry info by hand: local header at offset 0, real compressed length.
        int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(26));
        int csize = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(18));
        int method = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(8));
        var info = new ZipEntryInfo { Name = "x", Method = method, CompressedSize = csize, UncompressedSize = 1024, LocalHeaderOffset = 0 };
        return CountingEntryStream.Open(zip, info, cap, budget ?? new ZipReadBudget(), ct);
    }

    private static long Drain(Stream s)
    {
        var buf = new byte[8192];
        long total = 0, n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0) total += n;
        return total;
    }

    [Fact]
    public void HonestBomb_StoppedAtRatio_AfterAboutOneMiB()
    {
        var data = RawZipBuilder.DeflateRepeated(new byte[] { (byte)'a' }, 60L * 1024 * 1024);
        var zip = new RawZipBuilder().Add(new RawZipBuilder.Entry { Name = "x", Data = data, Method = 8, CentralCompressed = (ulong)data.Length, CentralUncompressed = 60UL << 20, LocalCompressed = (ulong)data.Length, LocalUncompressed = 60UL << 20 }).Build();
        using var s = OpenFirst(zip, 48L << 20);
        var ex = Assert.Throws<TableReadException>(() => Drain(s));
        Assert.Equal(TableReadCodes.FileUnsafe, ex.Code);
        Assert.True(s.ActualBytes < 4L << 20, "read " + s.ActualBytes);
    }

    [Fact]
    public void LyingSmallLength_RealHugeData_StoppedAtPartCap_CentralAndLocalLying()
    {
        // Stored data of 3 MiB of random bytes, headers say 1 KiB: the ratio is 1, so only the part cap stops it.
        var data = new byte[3 * 1024 * 1024];
        new System.Random(3).NextBytes(data);
        var zip = new RawZipBuilder().Add(new RawZipBuilder.Entry { Name = "x", Data = data, Method = 0, CentralCompressed = (ulong)data.Length, CentralUncompressed = 1024, LocalCompressed = (ulong)data.Length, LocalUncompressed = 1024 }).Build();
        using var s = OpenFirst(zip, 1L << 20);
        var ex = Assert.Throws<TableReadException>(() => Drain(s));
        Assert.Equal(TableReadCodes.FileUnsafe, ex.Code);
        Assert.True(s.ActualBytes <= (1L << 20) + 8192, "read " + s.ActualBytes);
    }

    [Fact]
    public void LyingBomb_FullPipeline_IsRefused_WithBoundedWork()
    {
        var zip = HostileFixtures.Get("LyingBomb");
        long before = GC.GetAllocatedBytesForCurrentThread();
        var outcome = T.Read(zip);
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(TableReadCodes.FileUnsafe, outcome.Failure!.Code);
        Assert.True(delta < 64L << 20, "allocated " + delta);
    }

    [Fact]
    public void HonestBomb_FullPipeline_IsRefused()
    {
        Assert.Equal(TableReadCodes.FileUnsafe, T.Read(HostileFixtures.Get("HonestBomb")).Failure!.Code);
    }

    [Fact]
    public void LyingLargeLength_RealSmall_ReadsFine()
    {
        var good = new TestXlsxBuilder().AddSheet("S", TestXlsxBuilder.TextSheet(new[] { new[] { "a" }, new[] { "1" } })).Build();
        var z = RawZipBuilder.FromValidXlsx(good);
        foreach (var e in z.Entries) { e.CentralUncompressed = 900_000; e.LocalUncompressed = 900_000; }
        var r = T.Domain(z.Build());
        Assert.Equal("1", T.Grid(r)[0][0]);
    }

    [Fact]
    public void RunningTotalAcrossParts_IsCapped()
    {
        var zip = new RawZipBuilder().AddStored("x", new byte[1000]).Build();
        var budget = new ZipReadBudget { Total = TableReadLimits.MaxTotalUncompressed - 10 };
        using var s = OpenFirst(zip, 1L << 20, budget);
        var ex = Assert.Throws<TableReadException>(() => Drain(s));
        Assert.Equal(TableReadCodes.FileUnsafe, ex.Code);
    }

    [Fact]
    public void DataDescriptorEntries_Read_BecauseCentralSizesAreUsed()
    {
        var good = new TestXlsxBuilder().AddSheet("S", TestXlsxBuilder.TextSheet(new[] { new[] { "a" }, new[] { "1" } })).Build();
        var z = RawZipBuilder.FromValidXlsx(good);
        foreach (var e in z.Entries) { e.Flags = 0x0008; e.LocalCompressed = 0; e.LocalUncompressed = 0; }
        Assert.Equal("1", T.Grid(T.Domain(z.Build()))[0][0]);
    }

    [Fact]
    public void SmallRepetitivePart_NotRefusedBelowTheFloor()
    {
        var data = RawZipBuilder.DeflateRepeated(new byte[] { (byte)' ' }, 500_000);
        var zip = new RawZipBuilder().Add(new RawZipBuilder.Entry { Name = "x", Data = data, Method = 8, CentralCompressed = (ulong)data.Length, CentralUncompressed = 500_000, LocalCompressed = (ulong)data.Length, LocalUncompressed = 500_000 }).Build();
        using var s = OpenFirst(zip, 1L << 20);
        Assert.Equal(500_000, Drain(s));
    }

    [Fact]
    public void DeadlineInsideRead_StopsTheRead()
    {
        var zip = new RawZipBuilder().AddStored("x", new byte[100_000]).Build();
        using var cts = new CancellationTokenSource();
        using var s = OpenFirst(zip, 1L << 20, null, cts.Token);
        var buf = new byte[1000];
        Assert.True(s.Read(buf, 0, buf.Length) > 0);
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => s.Read(buf, 0, buf.Length));
    }

    [Fact]
    public void CorruptDeflateData_IsFileInvalid()
    {
        var zip = new RawZipBuilder().Add(new RawZipBuilder.Entry { Name = "x", Data = Enumerable.Repeat((byte)0xFF, 64).ToArray(), Method = 8, CentralCompressed = 64, CentralUncompressed = 64, LocalCompressed = 64, LocalUncompressed = 64 }).Build();
        using var s = OpenFirst(zip, 1L << 20);
        var ex = Assert.Throws<TableReadException>(() => Drain(s));
        Assert.Equal(TableReadCodes.FileInvalid, ex.Code);
    }
}
