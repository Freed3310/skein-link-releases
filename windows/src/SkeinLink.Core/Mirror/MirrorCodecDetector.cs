namespace SkeinLink.Core.Mirror;

public static class MirrorCodecDetector
{
    public static bool IsHevc(ReadOnlySpan<byte> data)
    {
        bool sawAvcParameterSet = false;
        int i = 0;
        while (i + 3 < data.Length)
        {
            int startCodeLength = 0;
            if (data[i] == 0 && data[i + 1] == 0)
            {
                if (data[i + 2] == 1)
                    startCodeLength = 3;
                else if (i + 4 < data.Length && data[i + 2] == 0 && data[i + 3] == 1)
                    startCodeLength = 4;
            }

            if (startCodeLength == 0)
            {
                i++;
                continue;
            }

            int nalIndex = i + startCodeLength;
            i = nalIndex + 1;
            if (nalIndex >= data.Length)
                break;

            byte b0 = data[nalIndex];
            if ((b0 & 0x80) != 0)
                continue;

            if (nalIndex + 1 < data.Length)
            {
                byte b1 = data[nalIndex + 1];
                bool hevcHeaderValid = (b0 & 0x01) == 0 && (b1 & 0xF8) == 0 && (b1 & 0x07) >= 1;
                if (hevcHeaderValid)
                {
                    int hevcType = (b0 >> 1) & 0x3F;
                    if (hevcType is 32 or 33 or 34 or 19 or 20 or 21)
                        return true;
                }
            }

            int avcType = b0 & 0x1F;
            if (avcType is 7 or 8)
                sawAvcParameterSet = true;
        }

        if (sawAvcParameterSet)
            return false;

        return false;
    }
}
