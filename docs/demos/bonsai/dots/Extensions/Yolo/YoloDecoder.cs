// Ported from Bonsai.Yolo 0.1.0-rc.1, Copyright (c) Bonsai Foundation CIC and Contributors.
// MIT licence, see LICENSE-Bonsai.Yolo.txt next to this file.
// Changed: namespace, C# 5 syntax, and array-based tensor access. The predictions are read from
// the output array the model writes into, instead of a copy of the tensor made on every frame.

using System;
using System.Collections.Generic;
using OpenCV.Net;

namespace MachineVision.Yolo
{
    /// <summary>
    /// Decodes the dense prediction head shared by the YOLO tasks that localize objects. Every anchor
    /// of the grid carries a box and one score per class, and the boxes that pass the confidence
    /// threshold are reduced by class-agnostic non-maximum suppression and reported in the pixel
    /// coordinates of the image. A task that predicts more than a box per object appends its fields to
    /// each anchor: derived classes declare how many, and are handed the anchor each surviving box was
    /// decoded from so they can read those fields and report the object in whatever form their task
    /// reports it.
    /// </summary>
    internal abstract class YoloDecoder : YoloInference
    {
        /// <summary>
        /// A box that passed the confidence threshold, in image pixel coordinates, together with the
        /// index of the anchor it was decoded from so the remaining fields of that anchor can be read
        /// once suppression is done.
        /// </summary>
        protected struct Candidate
        {
            public float X1;

            public float Y1;

            public float X2;

            public float Y2;

            public float Score;

            public int Class;

            public int Anchor;
        }

        /// <summary>
        /// The prediction values of one frame together with the strides needed to address a field of
        /// an anchor, which differ between the exported and the transposed output layout.
        /// </summary>
        protected struct Predictions
        {
            public float[] Data;

            public int FieldStride;

            public int AnchorStride;

            public float GetField(int field, int anchor)
            {
                return Data[field * FieldStride + anchor * AnchorStride];
            }
        }

        protected const int BoxFields = 4;

        protected static readonly int ClassCount = Enum.GetValues(typeof(ObjectClass)).Length;

        private readonly List<Candidate> candidates = new List<Candidate>();

        private readonly List<Candidate> kept = new List<Candidate>();

        /// <summary>
        /// The number of fields each anchor carries after the box and the class scores. A model that
        /// predicts nothing further about an object adds none.
        /// </summary>
        protected virtual int ExtraFields
        {
            get { return 0; }
        }

        protected YoloDecoder(string modelPath, ExecutionProvider provider, int deviceId)
            : base(modelPath, provider, deviceId)
        {
        }

        /// <summary>
        /// Runs the model on an image and calls <paramref name="report"/> for every object found, with
        /// the box in image coordinates and everything needed to read the remaining fields of the
        /// anchor it came from. Nothing is reported for an empty image or after disposal.
        /// </summary>
        protected void Decode(IplImage image, float confidenceThreshold, float iouThreshold, Action<Candidate, BoundingBox, Predictions, Size, Transform> report)
        {
            Run(image, (results, transform) =>
            {
                OutputBuffer output = ReadResults(results);
                if (output == null)
                {
                    throw new InvalidOperationException("The model output is not a dense single-precision tensor.");
                }
                DecodeOutput(output, image.Size, transform, confidenceThreshold, iouThreshold, report);
            });
        }

        /// <summary>
        /// Selects the prediction tensor from the model outputs. The dense head is the only output of
        /// a detection model; derived classes override this to also keep the outputs their task needs,
        /// which are written again on the next run.
        /// </summary>
        protected virtual OutputBuffer ReadResults(OutputBuffer[] results)
        {
            foreach (OutputBuffer result in results)
            {
                if (result.Dimensions.Length == 3)
                {
                    return result;
                }
            }
            return null;
        }

        private void DecodeOutput(OutputBuffer output, Size imageSize, Transform transform, float confidenceThreshold, float iouThreshold, Action<Candidate, BoundingBox, Predictions, Size, Transform> report)
        {
            int[] shape = output.Dimensions;
            if (shape.Length != 3 || shape[0] != 1)
            {
                throw new InvalidOperationException(string.Format("Unexpected model output shape [{0}].", string.Join(", ", shape)));
            }
            int fields = BoxFields + ClassCount + ExtraFields;
            int anchors;
            int fieldStride;
            int anchorStride;
            if (shape[1] == fields)
            {
                anchors = shape[2];
                fieldStride = anchors;
                anchorStride = 1;
            }
            else
            {
                if (shape[2] != fields)
                {
                    throw new InvalidOperationException(string.Format("The model output has {0} fields per anchor, but {1} were expected: {2} box, {3} class and {4} additional.", Math.Max(shape[1], shape[2]), fields, BoxFields, ClassCount, ExtraFields));
                }
                anchors = shape[1];
                fieldStride = 1;
                anchorStride = fields;
            }
            Predictions predictions = new Predictions();
            predictions.Data = output.Data;
            predictions.FieldStride = fieldStride;
            predictions.AnchorStride = anchorStride;
            float[] data = predictions.Data;
            int scoreEnd = BoxFields + ClassCount;
            candidates.Clear();
            for (int i = 0; i < anchors; i++)
            {
                int offset = i * anchorStride;
                float score = 0f;
                int objectClass = 0;
                for (int j = BoxFields; j < scoreEnd; j++)
                {
                    float value = data[j * fieldStride + offset];
                    if (value > score)
                    {
                        score = value;
                        objectClass = j - BoxFields;
                    }
                }
                if (!(score < confidenceThreshold))
                {
                    float centerX = data[offset];
                    float centerY = data[fieldStride + offset];
                    float width = data[2 * fieldStride + offset];
                    float height = data[3 * fieldStride + offset];
                    Candidate candidate = new Candidate();
                    candidate.X1 = Clamp((centerX - width / 2f - (float)transform.PadX) / transform.Scale, 0f, imageSize.Width);
                    candidate.Y1 = Clamp((centerY - height / 2f - (float)transform.PadY) / transform.Scale, 0f, imageSize.Height);
                    candidate.X2 = Clamp((centerX + width / 2f - (float)transform.PadX) / transform.Scale, 0f, imageSize.Width);
                    candidate.Y2 = Clamp((centerY + height / 2f - (float)transform.PadY) / transform.Scale, 0f, imageSize.Height);
                    candidate.Score = score;
                    candidate.Class = objectClass;
                    candidate.Anchor = i;
                    if (candidate.X2 > candidate.X1 && candidate.Y2 > candidate.Y1)
                    {
                        candidates.Add(candidate);
                    }
                }
            }
            candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
            kept.Clear();
            foreach (Candidate candidate in candidates)
            {
                bool suppressed = false;
                foreach (Candidate other in kept)
                {
                    if (IntersectionOverUnion(candidate, other) > iouThreshold)
                    {
                        suppressed = true;
                        break;
                    }
                }
                if (!suppressed)
                {
                    kept.Add(candidate);
                    BoundingBox box = new BoundingBox(candidate.X1, candidate.Y1, candidate.X2 - candidate.X1, candidate.Y2 - candidate.Y1);
                    report(candidate, box, predictions, imageSize, transform);
                }
            }
        }

        private static float Clamp(float value, float min, float max)
        {
            if (!(value < min))
            {
                if (!(value > max))
                {
                    return value;
                }
                return max;
            }
            return min;
        }

        private static float IntersectionOverUnion(Candidate a, Candidate b)
        {
            float width = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1);
            float height = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
            if (width <= 0f || height <= 0f)
            {
                return 0f;
            }
            float intersection = width * height;
            float union = (a.X2 - a.X1) * (a.Y2 - a.Y1) + (b.X2 - b.X1) * (b.Y2 - b.Y1) - intersection;
            if (!(union > 0f))
            {
                return 0f;
            }
            return intersection / union;
        }
    }
}
