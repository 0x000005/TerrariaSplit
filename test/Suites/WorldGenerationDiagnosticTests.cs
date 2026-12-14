using System.Text;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Terraria.WorldGeneration;
using TerrariaSplit.Terraria.WorldGeneration.Simulation;

namespace TerrariaSplit.Tests;

internal static class WorldGenerationDiagnosticTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Sync("diagnostic pyramid replica records the opening-side tunnel top", TestSuite.Diagnostics, PyramidTunnelTopMeasurement, timeoutSeconds: 30);
        yield return TestCase.Sync("diagnostic coin piles require valid support and world-file frames count only their left half", TestSuite.Diagnostics, PyramidCoinPileMeasurement);
        yield return TestCase.Sync("diagnostic pyramid replica counts only gold coin piles", TestSuite.Diagnostics, PyramidRequirementThresholds);
        yield return TestCase.Sync("diagnostic world scanner measures the opening-side surface distance", TestSuite.Diagnostics, PyramidWorldScannerDepth);
    }

    private static void PyramidCoinPileMeasurement()
    {
        var metadata = new WorldSeedMetadata("1", SizeCode: 1, DifficultyCode: 0, HasCrimson: true, SpecialSeedMask: 0);
        var state = new WorldGenState(WorldOptions.FromMetadata(metadata));
        const int x = 100;
        const int y = 100;
        state.Tiles[x, y + 1].SetType(TerrariaSplit.Terraria.WorldGeneration.Simulation.TileIds.SandstoneBrick);
        state.Tiles[x + 1, y + 1].SetType(TerrariaSplit.Terraria.WorldGeneration.Simulation.TileIds.SandstoneBrick);

        Check.True(PyramidsPassReplica.TryPlacePyramidCoinPile(state, x, y, pileStyle: 16, out PyramidCoinPile pile));
        Check.Equal(PyramidCoinPileKind.Copper, pile.Kind);
        Check.False(PyramidsPassReplica.TryPlacePyramidCoinPile(state, x + 1, y, pileStyle: 18, out _));

        Check.True(PyramidCoinPileFrameClassifier.TryClassify(185, 576, 18, out PyramidCoinPileKind copper));
        Check.Equal(PyramidCoinPileKind.Copper, copper);
        Check.True(PyramidCoinPileFrameClassifier.TryClassify(185, 612, 18, out PyramidCoinPileKind silver));
        Check.Equal(PyramidCoinPileKind.Silver, silver);
        Check.True(PyramidCoinPileFrameClassifier.TryClassify(185, 648, 18, out PyramidCoinPileKind gold));
        Check.Equal(PyramidCoinPileKind.Gold, gold);
        Check.False(PyramidCoinPileFrameClassifier.TryClassify(185, 594, 18, out _));
        Check.False(PyramidCoinPileFrameClassifier.TryClassify(185, 576, 0, out _));
        Check.False(PyramidCoinPileFrameClassifier.TryClassify(186, 576, 18, out _));
    }

    private static void PyramidRequirementThresholds()
    {
        foreach (int maximum in new[] { 30, 20, 10 })
        {
            Check.True(AutoCreatePyramidFilterDepth.Matches(maximum, maximum));
            Check.False(AutoCreatePyramidFilterDepth.Matches(maximum + 1, maximum));
            Check.False(AutoCreatePyramidFilterDepth.Matches(-1, maximum));
        }
        Check.True(AutoCreatePyramidFilterDepth.Matches(0, AutoCreatePyramidFilterDepth.OpenAir));
        Check.False(AutoCreatePyramidFilterDepth.Matches(1, AutoCreatePyramidFilterDepth.OpenAir));
        Check.False(AutoCreatePyramidFilterDepth.Matches(2, AutoCreatePyramidFilterDepth.OpenAir));
        Check.False(AutoCreatePyramidFilterDepth.Matches(-1, AutoCreatePyramidFilterDepth.OpenAir));
        Check.Equal(-1, AutoCreatePyramidFilterDepth.NativeMaximum(AutoCreatePyramidFilterDepth.OpenAir));
        Check.Equal(0, AutoCreatePyramidFilterDepth.NativeMaximum(0));
        Check.True(AutoCreatePyramidCoinPileMinimum.Matches(3, 3));
        Check.False(AutoCreatePyramidCoinPileMinimum.Matches(2, 3));
        Check.True(AutoCreatePyramidCoinPileMinimum.Matches(4, 4));
        Check.False(AutoCreatePyramidCoinPileMinimum.Matches(3, 4));

        PyramidChest itemOnly = CreateChest(
            30,
            coinPileCount: 1,
            TerrariaSplit.Terraria.WorldGeneration.PyramidChestItemNames.SandstormInABottle);
        PyramidChest coinsOnly = CreateChest(
            30,
            coinPileCount: 3,
            TerrariaSplit.Terraria.WorldGeneration.PyramidChestItemNames.FlyingCarpet);
        Check.False(new[] { itemOnly, coinsOnly }.Any(chest =>
            PyramidSeedPreScreen.MatchesRequirements(
                chest,
                AutoCreatePyramidFilterItem.SandstormInABottleMask,
                coinPileMinimum: 3)));

        PyramidChest matching = CreateChest(
            tunnelSurfaceDistance: 6,
            coinPileCount: 3,
            TerrariaSplit.Terraria.WorldGeneration.PyramidChestItemNames.SandstormInABottle);
        Check.True(PyramidSeedPreScreen.MatchesRequirements(
            matching,
            AutoCreatePyramidFilterItem.SandstormInABottleMask,
            coinPileMinimum: 3));
        Check.False(PyramidSeedPreScreen.MatchesRequirements(
            matching with
            {
                CoinPiles =
                [
                    new PyramidCoinPile(0, 0, PyramidCoinPileKind.Copper),
                    new PyramidCoinPile(1, 0, PyramidCoinPileKind.Silver),
                    new PyramidCoinPile(2, 0, PyramidCoinPileKind.Copper)
                ]
            },
            AutoCreatePyramidFilterItem.SandstormInABottleMask,
            coinPileMinimum: 1));
        Check.True(PyramidSeedPreScreen.MatchesRequirements(
            matching with { TunnelSurfaceDistance = 36 },
            AutoCreatePyramidFilterItem.SandstormInABottleMask,
            coinPileMinimum: 3));

        static PyramidChest CreateChest(
            int tunnelSurfaceDistance,
            int coinPileCount,
            int itemType)
        {
            PyramidCoinPile[] coinPiles = Enumerable.Range(0, coinPileCount)
                .Select(index => new PyramidCoinPile(index, 0, PyramidCoinPileKind.Gold))
                .ToArray();
            return new PyramidChest(
                X: 100,
                Y: 100,
                Items: [new TerrariaSplit.Terraria.WorldGeneration.PyramidChestItem(0, itemType, 1, 0)],
                CoinPiles: coinPiles,
                TunnelTopX: 100,
                TunnelTopY: 50,
                TunnelOpeningSide: 1,
                TunnelSurfaceDistance: tunnelSurfaceDistance,
                CandidateIndex: 0,
                CandidateSourceIndex: 0,
                CandidateScanY: 40,
                CandidateSandDepth: 0,
                CandidateSandSpan: 0,
                CandidateActiveDepth: 0);
        }
    }

    private static void PyramidWorldScannerDepth()
    {
        using var directory = new TestDirectory();
        string leftPath = directory.Combine("left-depth-35.wld");
        string rightPath = directory.Combine("right-depth-36.wld");
        File.WriteAllBytes(leftPath, CreatePyramidPostFilterWorld(openingSide: -1, surfaceDistance: 35));
        File.WriteAllBytes(rightPath, CreatePyramidPostFilterWorld(openingSide: 1, surfaceDistance: 36));

        var scanner = new TerrariaWorldFilePyramidScanner();
        Check.True(scanner.TryScanCandidateItemChests(
            leftPath,
            AutoCreateWorldSize.Small,
            AutoCreatePyramidFilterItem.SandstormInABottleMask,
            out PyramidChestScanResult leftScan,
            out _,
            out _));
        Check.Equal(1, leftScan.Chests.Count);
        Check.Equal(-1, leftScan.Chests[0].TunnelOpeningSide);
        Check.Equal(35, leftScan.Chests[0].TunnelSurfaceDistance);

        Check.True(scanner.TryScanCandidateItemChests(
            rightPath,
            AutoCreateWorldSize.Small,
            AutoCreatePyramidFilterItem.SandstormInABottleMask,
            out PyramidChestScanResult rightScan,
            out _,
            out _));
        Check.Equal(1, rightScan.Chests.Count);
        Check.Equal(1, rightScan.Chests[0].TunnelOpeningSide);
        Check.Equal(36, rightScan.Chests[0].TunnelSurfaceDistance);

    }

    private static void PyramidTunnelTopMeasurement()
    {
        (string Seed, int X, int Y, int OpeningSide, int SurfaceDistance)[] samples =
        [
            ("1253175960", 2558, 301, 1, 23),
            ("1909291907", 1673, 251, -1, 23),
            ("251460947", 2612, 302, 1, 32),
            ("732094897", 1665, 286, -1, 1),
            ("152392711", 1782, 257, -1, 19),
            ("468249785", 2446, 262, 1, 28),
            ("2118316111", 1641, 306, 1, 8),
            ("1165828267", 2606, 299, 1, 19),
            ("1017563744", 2554, 322, 1, 18),
            ("1182504360", 2504, 282, 1, 13),
        ];

        foreach ((string seed, int expectedX, int expectedY, int expectedOpeningSide, int expectedSurfaceDistance) in samples)
        {
            var metadata = new WorldSeedMetadata(seed, SizeCode: 1, DifficultyCode: 0, HasCrimson: true, SpecialSeedMask: 0);
            StageOneReplicaResult result = new StageOneReplicaSimulator().Generate(metadata, TerrariaWorldGenerationVersion.Modern1458);
            Check.True(result.IsComplete);
            PyramidChestSet targetChests = result.State.ScanTargetPyramidChests();
            Check.Equal(1, targetChests.Chests.Count);
            PyramidChest chest = targetChests.Chests[0];
            PyramidCandidate candidate = result.State.PyramidCandidates[chest.CandidateIndex];

            Check.Equal(expectedX, chest.TunnelTopX);
            Check.Equal(expectedY, chest.TunnelTopY);
            Check.Equal(expectedOpeningSide, chest.TunnelOpeningSide);
            Check.Equal(expectedSurfaceDistance, chest.TunnelSurfaceDistance);
            Check.Equal(expectedOpeningSide, Math.Sign(chest.TunnelTopX - candidate.X));
            Check.False(result.State.Tiles[chest.TunnelTopX, chest.TunnelTopY].Active);
        }
    }

    private static byte[] CreatePyramidPostFilterWorld(int openingSide, int surfaceDistance)
    {
        const int version = 279;
        const int importanceCount = 753;
        const int width = 420;
        const int height = 420;
        const int centerX = 210;
        const int chestY = 130;
        const int surfaceY = 84;
        int tunnelTopY = surfaceY + surfaceDistance;
        var active = new bool[width, height];
        var type = new byte[width, height];
        var wall = new byte[width, height];

        for (int x = 0; x < width; x++)
        {
            for (int y = surfaceY; y < height; y++)
            {
                active[x, y] = true;
                type[x, y] = 53;
            }
        }

        for (int y = 70; y <= 210; y++)
        {
            int halfWidth = y - 69;
            for (int x = Math.Max(0, centerX - halfWidth); x <= Math.Min(width - 1, centerX + halfWidth); x++)
            {
                active[x, y] = true;
                type[x, y] = 151;
                wall[x, y] = 34;
            }
        }

        int normalizedSide = openingSide < 0 ? -1 : 1;
        int outerX = centerX + normalizedSide * 30;
        int innerX = centerX + normalizedSide * 10;
        for (int x = Math.Min(outerX, innerX); x <= Math.Max(outerX, innerX); x++)
        {
            for (int y = tunnelTopY; y <= tunnelTopY + 5; y++)
            {
                ClearWithPyramidWall(x, y);
            }
        }

        int pathLength = chestY - tunnelTopY;
        for (int y = tunnelTopY; y <= chestY + 6; y++)
        {
            double progress = Math.Clamp((y - tunnelTopY) / (double)Math.Max(1, pathLength), 0d, 1d);
            int pathX = (int)Math.Round(innerX + (centerX - innerX) * progress);
            for (int x = pathX - 3; x <= pathX + 3; x++)
            {
                ClearWithPyramidWall(x, y);
            }
        }

        for (int x = centerX - 15; x <= centerX + 15; x++)
        {
            for (int y = chestY - 10; y <= chestY + 10; y++)
            {
                ClearWithPyramidWall(x, y);
            }
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(version);
        writer.Write(0x026369676F6C6572UL);
        writer.Write((uint)0);
        writer.Write((ulong)0);
        writer.Write((short)3);
        long pointersPosition = stream.Position;
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write((ushort)importanceCount);
        writer.Write(new byte[(importanceCount + 7) / 8]);

        int headerOffset = checked((int)stream.Position);
        writer.Write("pyramid-post-filter-world");
        writer.Write("12345");
        writer.Write((ulong)version);
        writer.Write(Guid.Empty.ToByteArray());
        writer.Write(12345);
        writer.Write(0);
        writer.Write(width * 16);
        writer.Write(0);
        writer.Write(height * 16);
        writer.Write(height);
        writer.Write(width);
        writer.Write(0);
        for (int index = 0; index < 8; index++) writer.Write(false);
        writer.Write(DateTime.UnixEpoch.ToBinary());
        writer.Write((byte)0);
        for (int index = 0; index < 17; index++) writer.Write(0);
        writer.Write(centerX);
        writer.Write(120);
        writer.Write(120d);
        writer.Write(250d);
        writer.Write(0d);
        writer.Write(true);
        writer.Write(0);
        writer.Write(false);
        writer.Write(false);
        writer.Write(40);
        writer.Write(120);
        writer.Write(true);

        int tileOffset = checked((int)stream.Position);
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                byte header = 0;
                if (active[x, y]) header |= 2;
                if (wall[x, y] != 0) header |= 4;
                writer.Write(header);
                if (active[x, y]) writer.Write(type[x, y]);
                if (wall[x, y] != 0) writer.Write(wall[x, y]);
            }
        }

        int chestOffset = checked((int)stream.Position);
        writer.Write((short)1);
        writer.Write((short)40);
        writer.Write(centerX);
        writer.Write(chestY);
        writer.Write(string.Empty);
        writer.Write((short)1);
        writer.Write(TerrariaSplit.Terraria.Automation.PyramidChestItemNames.SandstormInABottle);
        writer.Write((byte)0);
        for (int slot = 1; slot < 40; slot++) writer.Write((short)0);

        long end = stream.Position;
        stream.Position = pointersPosition;
        writer.Write(headerOffset);
        writer.Write(tileOffset);
        writer.Write(chestOffset);
        stream.Position = end;
        return stream.ToArray();

        void ClearWithPyramidWall(int x, int y)
        {
            active[x, y] = false;
            type[x, y] = 0;
            wall[x, y] = 34;
        }
    }
}
