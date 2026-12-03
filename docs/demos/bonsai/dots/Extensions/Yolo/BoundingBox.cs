// Ported from Bonsai.Yolo 0.1.0-rc.1, Copyright (c) Bonsai Foundation CIC and Contributors.
// MIT licence, see LICENSE-Bonsai.Yolo.txt next to this file.
// Changed: namespace, and C# 5 syntax for the struct constructor.

using OpenCV.Net;

namespace MachineVision.Yolo
{
    /// <summary>
    /// An axis-aligned box in image pixel coordinates, given by its top-left corner and size.
    /// </summary>
    public struct BoundingBox
    {
        public float X { get; private set; }

        public float Y { get; private set; }

        public float Width { get; private set; }

        public float Height { get; private set; }

        /// <summary>
        /// The center of the box, in image pixel coordinates.
        /// </summary>
        public Point2f Center
        {
            get { return new Point2f(X + Width / 2f, Y + Height / 2f); }
        }

        public BoundingBox(float x, float y, float width, float height)
            : this()
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public override string ToString()
        {
            return string.Format("({0:F0}, {1:F0}, {2:F0}, {3:F0})", X, Y, Width, Height);
        }
    }
}
