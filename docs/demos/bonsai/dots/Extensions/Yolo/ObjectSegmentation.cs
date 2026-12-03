// Ported from Bonsai.Yolo 0.1.0-rc.1, Copyright (c) Bonsai Foundation CIC and Contributors.
// MIT licence, see LICENSE-Bonsai.Yolo.txt next to this file.
// Changed: namespace only.

using OpenCV.Net;

namespace MachineVision.Yolo
{
    /// <summary>
    /// A segmented object: the detection that located it, and the mask covering its shape. The mask is
    /// a single-channel image the size of the image the object was found in, where the pixels
    /// belonging to the object are 255 and the rest are zero. Masks are released by the garbage
    /// collector along with the segmentation that owns them.
    /// </summary>
    public class ObjectSegmentation
    {
        public ObjectDetection Detection { get; private set; }

        public IplImage Mask { get; private set; }

        public ObjectSegmentation(BoundingBox boundingBox, float confidence, ObjectClass objectClass, IplImage mask)
        {
            Detection = new ObjectDetection(boundingBox, confidence, objectClass);
            Mask = mask;
        }

        public override string ToString()
        {
            return Detection.ToString();
        }
    }
}
