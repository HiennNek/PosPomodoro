namespace PosturePomodoro.Agent.Camera;

/// <summary>Center-crops a square and bilinearly resizes BGRA pixels into a MoveNet tensor.</summary>
public static class FrameConverter
{
    public static void FillTensor(
        byte[] bgra,
        int width,
        int height,
        int stride,
        int targetSize,
        float[] tensor,
        bool nchw,
        out int cropX,
        out int cropY,
        out int cropSize,
        double? focusX = null,
        double? focusY = null)
    {
        cropSize = Math.Min(width, height);
        if (focusX.HasValue && focusY.HasValue)
        {
            // Center the square on the detected face (shifted down slightly so
            // shoulders stay in frame) instead of the geometric center.
            cropX = (int)Math.Clamp(focusX.Value * width - cropSize / 2.0, 0, Math.Max(0, width - cropSize));
            cropY = (int)Math.Clamp(focusY.Value * height - cropSize / 2.0, 0, Math.Max(0, height - cropSize));
        }
        else
        {
            cropX = (width - cropSize) / 2;
            cropY = (height - cropSize) / 2;
        }
        var plane = targetSize * targetSize;
        if (tensor.Length < plane * 3)
        {
            throw new ArgumentException("Tensor buffer is too small.", nameof(tensor));
        }

        for (var y = 0; y < targetSize; y++)
        {
            var sourceY = cropY + ((y + 0.5f) * cropSize / targetSize) - 0.5f;
            sourceY = Math.Clamp(sourceY, cropY, cropY + cropSize - 1);

            for (var x = 0; x < targetSize; x++)
            {
                var sourceX = cropX + ((x + 0.5f) * cropSize / targetSize) - 0.5f;
                sourceX = Math.Clamp(sourceX, cropX, cropX + cropSize - 1);

                SampleBilinear(
                    bgra, width, height, stride, sourceX, sourceY,
                    out var b, out var g, out var r);

                var pixel = y * targetSize + x;
                if (nchw)
                {
                    tensor[pixel] = r;
                    tensor[plane + pixel] = g;
                    tensor[plane * 2 + pixel] = b;
                }
                else
                {
                    var index = pixel * 3;
                    tensor[index] = r;
                    tensor[index + 1] = g;
                    tensor[index + 2] = b;
                }
            }
        }
    }

    private static void SampleBilinear(
        byte[] bgra,
        int width,
        int height,
        int stride,
        float x,
        float y,
        out float b,
        out float g,
        out float r)
    {
        var x0 = (int)MathF.Floor(x);
        var y0 = (int)MathF.Floor(y);
        var x1 = Math.Min(x0 + 1, width - 1);
        var y1 = Math.Min(y0 + 1, height - 1);
        var fx = x - x0;
        var fy = y - y0;

        var i00 = y0 * stride + x0 * 4;
        var i10 = y0 * stride + x1 * 4;
        var i01 = y1 * stride + x0 * 4;
        var i11 = y1 * stride + x1 * 4;

        b = Blend(bgra[i00], bgra[i10], bgra[i01], bgra[i11], fx, fy);
        g = Blend(bgra[i00 + 1], bgra[i10 + 1], bgra[i01 + 1], bgra[i11 + 1], fx, fy);
        r = Blend(bgra[i00 + 2], bgra[i10 + 2], bgra[i01 + 2], bgra[i11 + 2], fx, fy);
    }

    private static float Blend(byte a, byte b, byte c, byte d, float fx, float fy)
    {
        var top = a + (b - a) * fx;
        var bottom = c + (d - c) * fx;
        return top + (bottom - top) * fy;
    }
}
