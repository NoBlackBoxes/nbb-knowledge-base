// Ported from Bonsai.Yolo 0.1.0-rc.1, Copyright (c) Bonsai Foundation CIC and Contributors.
// MIT licence, see LICENSE-Bonsai.Yolo.txt next to this file.
// Changed: namespace only.

namespace MachineVision.Yolo
{
    /// <summary>
    /// A single detected object: its bounding box, confidence score and class. A model that predicts
    /// more than this about an object reports it as a derived type.
    /// </summary>
    public class ObjectDetection
    {
        public BoundingBox BoundingBox { get; private set; }

        public float Confidence { get; private set; }

        public ObjectClass ObjectClass { get; private set; }

        public ObjectDetection(BoundingBox boundingBox, float confidence, ObjectClass objectClass)
        {
            BoundingBox = boundingBox;
            Confidence = confidence;
            ObjectClass = objectClass;
        }

        public override string ToString()
        {
            return string.Format("{0} {1:F2} {2}", ObjectClass, Confidence, BoundingBox);
        }
    }
}
