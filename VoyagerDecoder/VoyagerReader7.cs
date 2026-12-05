/* Copyright 2026 Mark McCarron
 * 
 * Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), 
 * to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, 
 * and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:
 * 
 * The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
 * 
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, 
 * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER 
 * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER 
 * DEALINGS IN THE SOFTWARE.
 * 
 * 
 * 
 * 
 * VoyagerReader7
 * 
 * This file reads and decodes images, in stereo IEEE Float format, from the Voyager Golden Record.
 *  
 */

using System.Drawing.Imaging;

namespace VoyagerImageDecoder
{
    public class VoyagerReader7
    {
        private int x, y;
        private List<Bitmap> leftExtractedImages;
        private List<Bitmap> rightExtractedImages;
        private float[] leftSamples, rightSamples;

        public VoyagerReader7()
        {
            leftExtractedImages = new List<Bitmap>();
            rightExtractedImages = new List<Bitmap>();
        }

        public float LowerPercentile { get; set; } = 0.01f;
        public float UpperPercentile { get; set; } = 0.99f;
        public float Gamma { get; set; } = 1.0f;
        public bool InvertLuminosity { get; set; } = false;
        public double SamplesPerPixel { get; set; } = 7.16;
        public bool EnableBaselineCorrection { get; set; } = false;
        public double BaselineDecayAmplitude { get; set; } = 0.315865;
        public double BaselineDecayTimeConstant { get; set; } = 93.147;
        public double BaselineCorrectionStrength { get; set; } = 1.0;

        public Tuple<List<Bitmap>, List<Bitmap>> ExtractImages(List<ImageSegment> imageParams, string filePath, int windowLength)
        {
            foreach (ImageSegment s in imageParams)
            {
                s.Start = (s.StartSample * 8) + s.Header;
                s.Length = s.LengthSample * 8;
                ReadWav(s, filePath, windowLength);
            }

            return new Tuple<List<Bitmap>, List<Bitmap>>(leftExtractedImages, rightExtractedImages);
        }

        private void ReadWav(ImageSegment s, string filePath, int windowLength)
        {
            byte[] buffer = new byte[s.Length];

            using (FileStream fr = new FileStream(filePath, FileMode.Open))
            {
                fr.Seek(s.Start, System.IO.SeekOrigin.Begin);
                fr.Read(buffer, 0, buffer.Length);
            }

            Tuple<byte[], byte[]> channelBuffer = SplitChannels(buffer);
            float[] leftSampleBuffer = ConvertFromByteArrayToFloatArray(channelBuffer.Item1);
            float[] rightSampleBuffer = ConvertFromByteArrayToFloatArray(channelBuffer.Item2);

            if (s.Channel == StereoChannel.Left)
            {
                leftSampleBuffer = Invert(leftSampleBuffer);
                leftSampleBuffer = OffsetColor(leftSampleBuffer);

                leftSamples = leftSampleBuffer;
                List<ImageColumn> leftic = ProcessChannel(leftSampleBuffer, windowLength, s.Offset);

                GenerateImage(leftic, ref leftExtractedImages);
            }
            else
            {
                rightSampleBuffer = Invert(rightSampleBuffer);
                rightSampleBuffer = OffsetColor(rightSampleBuffer);
                rightSamples = rightSampleBuffer;
                List<ImageColumn> rightic = ProcessChannel(rightSampleBuffer, windowLength, s.Offset);
                GenerateImage(rightic, ref rightExtractedImages);
            }

        }

        private void GenerateImage(List<ImageColumn> ic, ref List<Bitmap> images)
        {
            if (ic.Count == 0)
                return;

            if (!float.IsFinite(LowerPercentile) ||
                !float.IsFinite(UpperPercentile) ||
                LowerPercentile < 0.0f ||
                UpperPercentile > 1.0f ||
                LowerPercentile >= UpperPercentile)
            {
                throw new InvalidOperationException(
                    "Invalid percentile boundaries.");
            }

            if (!float.IsFinite(Gamma) || Gamma <= 0.0f)
            {
                throw new InvalidOperationException(
                    "Gamma must be finite and greater than zero.");
            }

            List<float> luminosities = new List<float>(ic.Count * 384);

            // Collect the averaged luminosity of each valid pixel.
            foreach (ImageColumn im in ic)
            {
                if (im.d <= 0)
                    continue;

                foreach (float pixel in im.PixelPack)
                {
                    float luminosity = pixel / im.d;

                    if (float.IsFinite(luminosity))
                        luminosities.Add(luminosity);
                }
            }

            if (luminosities.Count == 0)
                return;

            float[] sortedValues = luminosities.ToArray();

            Array.Sort(sortedValues);

            float minimum = CalculatePercentile(
                sortedValues,
                LowerPercentile);

            float maximum = CalculatePercentile(
                sortedValues,
                UpperPercentile);

            // Fall back to the full range if the percentile range collapses.
            if (maximum <= minimum)
            {
                minimum = sortedValues[0];
                maximum = sortedValues[sortedValues.Length - 1];
            }

            Bitmap img = new Bitmap(
                ic.Count,
                384,
                PixelFormat.Format32bppArgb);

            for (int column = 0; column < ic.Count; column++)
            {
                ImageColumn im = ic[column];

                for (int row = 0; row < 384; row++)
                {
                    Color colour = Color.White;

                    if (row < im.PixelPack.Length &&
                        float.IsFinite(im.PixelPack[row]))
                    {
                        colour = GreyscaleMapper(
                            im.PixelPack[row],
                            im.d,
                            minimum,
                            maximum,
                            Gamma);
                    }

                    img.SetPixel(column, row, colour);
                }
            }

            images.Add(img);
        }

        public Color GreyscaleMapper(float data, int d, float minimum, float maximum, float gamma = 1.0f)
        {
            if (d <= 0)
                return Color.White;

            float range = maximum - minimum;

            if (range <= 0.0f)
                return Color.Gray;

            float luminosity = data / d;

            luminosity = (luminosity - minimum) / range;

            luminosity = Math.Clamp(luminosity, 0.0f, 1.0f);

            if (InvertLuminosity)
            {
                luminosity = 1.0f - luminosity;
            }

            luminosity = MathF.Pow(luminosity, gamma);

            int intensity = (int)Math.Round(luminosity * 255.0f);

            return Color.FromArgb(
                255,
                intensity,
                intensity,
                intensity);
        }

        public List<Bitmap> ReprocessLeftChannel(int offset)
        {
            leftExtractedImages.Clear();
            GenerateImage(ProcessChannel(leftSamples, 3400, offset), ref leftExtractedImages);
            return leftExtractedImages;
        }

        public List<Bitmap> ReprocessRightChannel(int offset)
        {
            rightExtractedImages.Clear();

            GenerateImage(ProcessChannel(rightSamples, 3400, offset), ref rightExtractedImages);

            return rightExtractedImages;
        }

        private List<ImageColumn> ProcessChannel(float[] samples, int windowLength, int offset)
        {
            List<ImageColumn> ics = new List<ImageColumn>();
            int currentIndex = 0;

            for (int j = 0; j < samples.Length / windowLength; j++)
            {
                ImageColumn ic = new ImageColumn();
                ic.Index = j;

                float[] sampleBuffer = new float[windowLength];
                Array.Copy(samples, currentIndex, sampleBuffer, 0, windowLength);
                ic.Start = FindStartPeak(sampleBuffer) + offset;

                ic.End = FindEndPeak(sampleBuffer);

                int requiredSamples = (int)Math.Ceiling(
                    384 * SamplesPerPixel);

                if (ic.Start < 0 ||
                    ic.Start > sampleBuffer.Length - requiredSamples)
                {
                    throw new InvalidOperationException(
                        $"Invalid image boundaries in column {j}.");
                }

                ic.RawSamples = new float[requiredSamples];

                Array.Copy(
                    sampleBuffer,
                    ic.Start,
                    ic.RawSamples,
                    0,
                    requiredSamples);

                ic.PixelPack = PixelPack(
                    ic.RawSamples,
                    SamplesPerPixel);

                ic.d = 1;

                CorrectBaseline(ic);

                ics.Add(ic);

                currentIndex += ic.End;
            }

            return ics;
        }

        private float[] PixelPack(float[] data, double samplesPerPixel)
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data));

            if (!double.IsFinite(samplesPerPixel) ||
                samplesPerPixel <= 0.0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(samplesPerPixel));
            }

            const int pixelCount = 384;

            double requiredSamples = pixelCount * samplesPerPixel;

            if (requiredSamples > data.Length)
            {
                throw new ArgumentException(
                    "Insufficient samples for the requested sampling rate.",
                    nameof(data));
            }

            float[] pixels = new float[pixelCount];

            for (int pixel = 0; pixel < pixelCount; pixel++)
            {
                double start = pixel * samplesPerPixel;

                double end = (pixel + 1) * samplesPerPixel;

                int firstSample = (int)Math.Floor(start);

                int lastSample = (int)Math.Ceiling(end);

                double weightedSum = 0.0;

                double totalWeight = 0.0;

                for (int sample = firstSample;
                    sample < lastSample;
                    sample++)
                {
                    double overlapStart = Math.Max(start, sample);

                    double overlapEnd = Math.Min(end, sample + 1.0);

                    double weight = overlapEnd - overlapStart;

                    if (weight <= 0.0)
                        continue;

                    weightedSum += data[sample] * weight;

                    totalWeight += weight;
                }

                pixels[pixel] = (float)(weightedSum / totalWeight);
            }

            return pixels;
        }

        private Tuple<byte[], byte[]> SplitChannels(byte[] bytes)
        {
            byte[] left = new byte[bytes.Length / 2];
            byte[] right = new byte[bytes.Length / 2];
            int index = 0;

            for (int i = 0; i < left.Length; i += 4)
            {
                left[i] = bytes[index++];
                left[i + 1] = bytes[index++];
                left[i + 2] = bytes[index++];
                left[i + 3] = bytes[index++];
                right[i] = bytes[index++];
                right[i + 1] = bytes[index++];
                right[i + 2] = bytes[index++];
                right[i + 3] = bytes[index++];
            }

            return new Tuple<byte[], byte[]>(left, right);
        }

        private float[] ConvertFromByteArrayToFloatArray(byte[] data)
        {
            float[] dataInt = new float[data.Length / 4];
            int index = 0;

            for (int i = 0; i < data.Length; i += 4)
            {
                dataInt[index++] = System.BitConverter.ToSingle(data, i);
            }

            return dataInt;
        }

        private float[] Invert(float[] data)
        {
            for (int i = 0; i < data.Length; i++)
                data[i] = -data[i];

            return data;
        }

        public float[] OffsetColor(float[] data)
        {
            float minimum = data.Min();
            float maximum = data.Max();

            float range = maximum - minimum;

            if (range <= 0.0f)
                return new float[data.Length];

            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (data[i] - minimum) / range;
            }

            return data;
        }

        private int FindStartPeak(float[] data)
        {
            float b = float.MinValue;
            int index = 0;

            for (int i = 0; i < 1000; i++)
            {
                if (data[i] > b)
                {
                    b = data[i];
                    index = i;
                }
            }

            return index;
        }

        private int FindEndPeak(float[] data)
        {
            float b = float.MaxValue;
            int index = 2500;

            for (int i = 2500; i < data.Length; i++)
            {
                if (data[i] < b)
                {
                    b = data[i];
                    index = i;
                }
            }

            return index;
        }

        private float CalculatePercentile(float[] sortedValues, float percentile)
        {
            if (sortedValues.Length == 0)
                throw new ArgumentException("No pixel values supplied.");

            if (!float.IsFinite(percentile) ||
                percentile < 0.0f ||
                percentile > 1.0f)
            {
                throw new ArgumentOutOfRangeException(nameof(percentile));
            }

            float position = (sortedValues.Length - 1) * percentile;

            int lowerIndex = (int)Math.Floor(position);
            int upperIndex = (int)Math.Ceiling(position);

            if (lowerIndex == upperIndex)
                return sortedValues[lowerIndex];

            float fraction = position - lowerIndex;

            float lowerValue = sortedValues[lowerIndex];
            float upperValue = sortedValues[upperIndex];

            return lowerValue + ((upperValue - lowerValue) * fraction);
        }

        private void CorrectBaseline(ImageColumn column)
        {
            if (!EnableBaselineCorrection)
                return;

            if (column.d <= 0)
                return;

            if (BaselineDecayTimeConstant <= 0.0)
            {
                throw new InvalidOperationException(
                    "The baseline decay time constant must be positive.");
            }

            for (int y = 0; y < column.PixelPack.Length; y++)
            {
                double decay = BaselineDecayAmplitude *
                    Math.Exp(-y / BaselineDecayTimeConstant);

                double correction = decay *
                    BaselineCorrectionStrength;

                column.PixelPack[y] -= (float)(correction * column.d);
            }
        }
    }
}
