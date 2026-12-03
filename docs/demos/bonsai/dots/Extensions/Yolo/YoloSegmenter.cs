// Ported from Bonsai.Yolo 0.1.0-rc.1, Copyright (c) Bonsai Foundation CIC and Contributors.
// MIT licence, see LICENSE-Bonsai.Yolo.txt next to this file.
// Changed: namespace, C# 5 syntax, and array-based tensor access. The prototype matrix is mapped
// onto the pinned output array the model writes into, instead of a copy made on every frame.

using System;
using System.Runtime.InteropServices;
using OpenCV.Net;

namespace MachineVision.Yolo
{
    /// <summary>
    /// Reports each object the decoder finds as a segmentation, reading the mask coefficients that a
    /// segmentation model appends to every anchor. The prototypes of a frame are held in a pinned
    /// buffer mapped as a [prototypes, pixels] matrix, so the mask of an object is a single matrix
    /// product away: multiplying its coefficients by that matrix gives its mask over the prototype
    /// grid, which covers the letterboxed input at a quarter of its resolution.
    /// </summary>
    internal sealed class YoloSegmenter : YoloDecoder
    {
        private float maskThreshold;

        private int protoCount;

        private int protoWidth;

        private int protoHeight;

        private IntPtr protoData;

        private Mat protoMatrix;

        private float[] coefficientBuffer;

        private GCHandle coefficientHandle;

        private Mat coefficients;

        private GCHandle maskHandle;

        private Mat maskRow;

        private Mat maskPlane;

        protected override int ExtraFields
        {
            get { return protoCount; }
        }

        public YoloSegmenter(string modelPath, ExecutionProvider provider, int deviceId)
            : base(modelPath, provider, deviceId)
        {
        }

        public ObjectSegmentationCollection Segment(IplImage image, float confidenceThreshold, float iouThreshold, float threshold)
        {
            maskThreshold = Logit(threshold);
            ObjectSegmentationCollection segmentations = new ObjectSegmentationCollection(image);
            Decode(image, confidenceThreshold, iouThreshold, (candidate, box, predictions, imageSize, transform) =>
            {
                segmentations.Add(new ObjectSegmentation(box, candidate.Score, (ObjectClass)candidate.Class, CreateMask(candidate, predictions, imageSize, transform)));
            });
            return segmentations;
        }

        protected override OutputBuffer ReadResults(OutputBuffer[] results)
        {
            OutputBuffer predictions = null;
            OutputBuffer prototypes = null;
            foreach (OutputBuffer result in results)
            {
                if (result.Dimensions.Length == 3)
                {
                    predictions = result;
                }
                else if (result.Dimensions.Length == 4)
                {
                    prototypes = result;
                }
            }
            if (prototypes == null)
            {
                throw new InvalidOperationException("The model has no mask prototype output. Export a segmentation model.");
            }
            StorePrototypes(prototypes);
            return predictions;
        }

        private void StorePrototypes(OutputBuffer prototypes)
        {
            int[] shape = prototypes.Dimensions;
            if (shape[0] != 1)
            {
                throw new InvalidOperationException(string.Format("The mask prototype output must have shape [1, prototypes, height, width], but has shape [{0}].", string.Join(", ", shape)));
            }
            EnsureBuffers(shape[1], shape[3], shape[2], prototypes.Pointer);
        }

        private void EnsureBuffers(int count, int width, int height, IntPtr data)
        {
            if (protoMatrix == null || count != protoCount || width != protoWidth || height != protoHeight || data != protoData)
            {
                ReleaseBuffers();
                protoCount = count;
                protoWidth = width;
                protoHeight = height;
                protoData = data;
                int pixels = width * height;
                protoMatrix = new Mat(count, pixels, Depth.F32, 1, data);
                coefficientBuffer = new float[count];
                coefficientHandle = GCHandle.Alloc(coefficientBuffer, GCHandleType.Pinned);
                coefficients = new Mat(1, count, Depth.F32, 1, coefficientHandle.AddrOfPinnedObject());
                maskHandle = GCHandle.Alloc(new float[pixels], GCHandleType.Pinned);
                IntPtr mask = maskHandle.AddrOfPinnedObject();
                maskRow = new Mat(1, pixels, Depth.F32, 1, mask);
                maskPlane = new Mat(height, width, Depth.F32, 1, mask);
            }
        }

        private IplImage CreateMask(Candidate candidate, Predictions predictions, Size imageSize, Transform transform)
        {
            Rect region = ImageRegion(candidate, imageSize);
            if (region.Width < 1 || region.Height < 1)
            {
                return null;
            }
            int firstCoefficient = BoxFields + ClassCount;
            for (int i = 0; i < protoCount; i++)
            {
                coefficientBuffer[i] = predictions.GetField(firstCoefficient + i, candidate.Anchor);
            }
            CV.MatMul(coefficients, protoMatrix, maskRow);
            IplImage mask = new IplImage(imageSize, IplDepth.U8, 1);
            mask.SetZero();
            using (Mat source = maskPlane.GetSubRect(PrototypeRegion(region, transform)))
            using (IplImage destination = mask.GetSubRect(region))
            using (IplImage scaled = new IplImage(new Size(region.Width, region.Height), IplDepth.F32, 1))
            {
                CV.Resize(source, scaled);
                CV.Threshold(scaled, destination, maskThreshold, 255.0, ThresholdTypes.Binary);
                return mask;
            }
        }

        /// <summary>
        /// The whole pixels of the image covered by the box of a candidate.
        /// </summary>
        private static Rect ImageRegion(Candidate candidate, Size imageSize)
        {
            int x1 = Clamp((int)Math.Floor(candidate.X1), 0, imageSize.Width - 1);
            int y1 = Clamp((int)Math.Floor(candidate.Y1), 0, imageSize.Height - 1);
            int x2 = Clamp((int)Math.Ceiling(candidate.X2), x1 + 1, imageSize.Width);
            int y2 = Clamp((int)Math.Ceiling(candidate.Y2), y1 + 1, imageSize.Height);
            return new Rect(x1, y1, x2 - x1, y2 - y1);
        }

        /// <summary>
        /// The cells of the prototype grid covering a region of the image, found by mapping the region
        /// into the letterbox and then onto the grid.
        /// </summary>
        private Rect PrototypeRegion(Rect region, Transform transform)
        {
            float scaleX = (float)protoWidth / (float)inputWidth;
            float scaleY = (float)protoHeight / (float)inputHeight;
            float left = ((float)region.X * transform.Scale + (float)transform.PadX) * scaleX;
            float top = ((float)region.Y * transform.Scale + (float)transform.PadY) * scaleY;
            float right = ((float)(region.X + region.Width) * transform.Scale + (float)transform.PadX) * scaleX;
            float bottom = ((float)(region.Y + region.Height) * transform.Scale + (float)transform.PadY) * scaleY;
            int x1 = Clamp((int)Math.Floor(left), 0, protoWidth - 1);
            int y1 = Clamp((int)Math.Floor(top), 0, protoHeight - 1);
            int x2 = Clamp((int)Math.Ceiling(right), x1 + 1, protoWidth);
            int y2 = Clamp((int)Math.Ceiling(bottom), y1 + 1, protoHeight);
            return new Rect(x1, y1, x2 - x1, y2 - y1);
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value >= min)
            {
                if (value <= max)
                {
                    return value;
                }
                return max;
            }
            return min;
        }

        private static float Logit(float probability)
        {
            float clamped = Math.Min(Math.Max(probability, 1E-06f), 0.999999f);
            return (float)Math.Log(clamped / (1f - clamped));
        }

        protected override void Release()
        {
            ReleaseBuffers();
            base.Release();
        }

        private void ReleaseBuffers()
        {
            if (protoMatrix != null)
            {
                protoMatrix.Dispose();
                protoMatrix = null;
            }
            if (coefficients != null)
            {
                coefficients.Dispose();
                coefficients = null;
            }
            if (maskRow != null)
            {
                maskRow.Dispose();
                maskRow = null;
            }
            if (maskPlane != null)
            {
                maskPlane.Dispose();
                maskPlane = null;
            }
            if (coefficientHandle.IsAllocated)
            {
                coefficientHandle.Free();
            }
            if (maskHandle.IsAllocated)
            {
                maskHandle.Free();
            }
            protoData = IntPtr.Zero;
            coefficientBuffer = null;
        }
    }
}
