using System.Numerics;

namespace PiLink;

public static class Spectrum
{
    /// <summary>One-sided peak amplitude in ADC counts. Bin k is k * sampleRateHz / N.</summary>
    public static double[] Compute(int[] samples)
    {
        int n = samples.Length;
        if (n < 4 || !BitOperations.IsPow2(n)) throw new ArgumentException("Expected a power of two.");
        double mean = samples.Average();
        var vector = new Complex[n];
        int j = 0;
        for (int i = 0; i < n; i++)
        {
            double window = 0.5 - 0.5 * Math.Cos(Math.Tau * i / n);
            vector[j] = (samples[i] - mean) * window;
            int bit = n / 2;
            while (bit != 0 && (j & bit) != 0)
            {
                j ^= bit;
                bit >>= 1;
            }
            j ^= bit;
        }
        for (int size = 2; size <= n; size *= 2)
        {
            for (int k = 0; k < size / 2; k++)
            {
                var weight = Complex.FromPolarCoordinates(1, -Math.Tau * k / size);
                for (int i = k; i < n; i += size)
                {
                    int right = i + size / 2;
                    Complex value = vector[right] * weight;
                    vector[right] = vector[i] - value;
                    vector[i] += value;
                }
            }
        }
        double[] amplitude = new double[n / 2 + 1];
        for (int k = 0; k <= n / 2; k++)
            amplitude[k] = vector[k].Magnitude * (k == 0 || k == n / 2 ? 2 : 4) / n;
        return amplitude;
    }
}
