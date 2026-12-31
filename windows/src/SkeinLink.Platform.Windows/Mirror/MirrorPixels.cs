namespace SkeinLink.Platform.Windows.Mirror;

public static class MirrorPixels
{
    private const int ClampOffset = 512;
    private static readonly int[] YTable = new int[256];
    private static readonly int[] RvTable = new int[256];
    private static readonly int[] GuTable = new int[256];
    private static readonly int[] GvTable = new int[256];
    private static readonly int[] BuTable = new int[256];
    private static readonly byte[] ClampTable = new byte[1280];

    static MirrorPixels()
    {
        for (int i = 0; i < 256; i++)
        {
            int c = i - 16;
            int d = i - 128;
            YTable[i] = 298 * c + 128;
            RvTable[i] = 409 * d;
            GuTable[i] = -100 * d;
            GvTable[i] = -208 * d;
            BuTable[i] = 516 * d;
        }
        for (int i = 0; i < ClampTable.Length; i++)
        {
            int v = i - ClampOffset;
            ClampTable[i] = (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
        }
    }

    public static byte[] ToBgra(byte[] nv12, int width, int height)
    {
        var output = new byte[width * height * 4];
        ToBgra(nv12, width, height, output);
        return output;
    }

    public static void ToBgra(ReadOnlySpan<byte> nv12, int width, int height, Span<byte> destination)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(width), "NV12 dimensions must be positive and even.");
        if (destination.Length < width * height * 4)
            throw new ArgumentException("Destination buffer is too small for BGRA8.", nameof(destination));

        int stride = width, rows = height;
        int packedLength = width * height * 3 / 2;
        if (nv12.Length != packedLength)
        {
            rows = (height + 15) & ~15;
            if (nv12.Length * 2 % (3 * rows) != 0)
                throw new InvalidDataException("Unexpected NV12 pitch");
            stride = nv12.Length * 2 / (3 * rows);
            if (stride < width || stride * rows * 3 / 2 != nv12.Length)
                throw new InvalidDataException("Unexpected NV12 pitch");
        }

        ToBgraCore(nv12, width, height, stride, rows, destination);
    }

    public static void ToBgra(ReadOnlySpan<byte> nv12, int width, int height, int explicitStride, int explicitRows, Span<byte> destination)
    {
        if (explicitStride <= 0 || explicitRows <= 0 || explicitStride < width || explicitRows < height)
        {
            ToBgra(nv12, width, height, destination);
            return;
        }
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(width), "NV12 dimensions must be positive and even.");
        if (destination.Length < width * height * 4)
            throw new ArgumentException("Destination buffer is too small for BGRA8.", nameof(destination));

        ToBgraCore(nv12, width, height, explicitStride, explicitRows, destination);
    }

    private static unsafe void ToBgraCore(
        ReadOnlySpan<byte> nv12,
        int width,
        int height,
        int stride,
        int rows,
        Span<byte> destination)
    {
        int requiredBytes = stride * rows + (height / 2 - 1) * stride + width;
        if (nv12.Length < requiredBytes)
            throw new InvalidDataException("NV12 buffer is smaller than declared dimensions.");

        fixed (byte* srcBase = nv12)
        fixed (byte* dstBase = destination)
        fixed (int* yTab = YTable)
        fixed (int* rvTab = RvTable)
        fixed (int* guTab = GuTable)
        fixed (int* gvTab = GvTable)
        fixed (int* buTab = BuTable)
        fixed (byte* clampBase = ClampTable)
        {
            byte* clamp = clampBase + ClampOffset;
            byte* uvBase = srcBase + stride * rows;
            int dstStride = width * 4;
            int pairRows = height >> 1;

            if (pairRows < 128 || Environment.ProcessorCount <= 1)
            {
                ConvertBand(srcBase, uvBase, dstBase, width, stride, dstStride, 0, pairRows, yTab, rvTab, guTab, gvTab, buTab, clamp);
                return;
            }

            nint sAddr = (nint)srcBase;
            nint uvAddr = (nint)uvBase;
            nint dAddr = (nint)dstBase;
            nint yAddr = (nint)yTab;
            nint rvAddr = (nint)rvTab;
            nint guAddr = (nint)guTab;
            nint gvAddr = (nint)gvTab;
            nint buAddr = (nint)buTab;
            nint cAddr = (nint)clamp;

            int bands = Math.Min(Environment.ProcessorCount, 8);
            int bandRows = (pairRows + bands - 1) / bands;
            Parallel.For(0, bands, band =>
            {
                int startPair = band * bandRows;
                int endPair = Math.Min(pairRows, startPair + bandRows);
                if (startPair < endPair)
                {
                    ConvertBand(
                        (byte*)sAddr, (byte*)uvAddr, (byte*)dAddr,
                        width, stride, dstStride, startPair, endPair,
                        (int*)yAddr, (int*)rvAddr, (int*)guAddr, (int*)gvAddr, (int*)buAddr, (byte*)cAddr);
                }
            });
        }
    }

    private static unsafe void ConvertBand(
        byte* srcBase,
        byte* uvBase,
        byte* dstBase,
        int width,
        int stride,
        int dstStride,
        int startPairRow,
        int endPairRow,
        int* yTab,
        int* rvTab,
        int* guTab,
        int* gvTab,
        int* buTab,
        byte* clamp)
    {
        for (int py = startPairRow; py < endPairRow; py++)
        {
            int y = py << 1;
            byte* y0 = srcBase + y * stride;
            byte* y1 = y0 + stride;
            byte* uv = uvBase + py * stride;
            uint* d0 = (uint*)(dstBase + y * dstStride);
            uint* d1 = (uint*)(dstBase + (y + 1) * dstStride);

            int pairs = width >> 1;
            for (int px = 0; px < pairs; px++)
            {
                int u = uv[0];
                int v = uv[1];
                uv += 2;

                int rUv = rvTab[v];
                int gUv = guTab[u] + gvTab[v];
                int bUv = buTab[u];

                int yt00 = yTab[y0[0]];
                int yt01 = yTab[y0[1]];
                y0 += 2;
                int yt10 = yTab[y1[0]];
                int yt11 = yTab[y1[1]];
                y1 += 2;

                d0[0] = (uint)(clamp[(yt00 + bUv) >> 8] | (clamp[(yt00 + gUv) >> 8] << 8) | (clamp[(yt00 + rUv) >> 8] << 16) | 0xFF000000);
                d0[1] = (uint)(clamp[(yt01 + bUv) >> 8] | (clamp[(yt01 + gUv) >> 8] << 8) | (clamp[(yt01 + rUv) >> 8] << 16) | 0xFF000000);
                d0 += 2;

                d1[0] = (uint)(clamp[(yt10 + bUv) >> 8] | (clamp[(yt10 + gUv) >> 8] << 8) | (clamp[(yt10 + rUv) >> 8] << 16) | 0xFF000000);
                d1[1] = (uint)(clamp[(yt11 + bUv) >> 8] | (clamp[(yt11 + gUv) >> 8] << 8) | (clamp[(yt11 + rUv) >> 8] << 16) | 0xFF000000);
                d1 += 2;
            }
        }
    }
}
