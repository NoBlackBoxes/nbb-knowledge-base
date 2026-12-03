// Ported from Bonsai.Yolo 0.1.0-rc.1, Copyright (c) Bonsai Foundation CIC and Contributors.
// MIT licence, see LICENSE-Bonsai.Yolo.txt next to this file.
// Changed: namespace only.

using System.Collections.ObjectModel;
using OpenCV.Net;

namespace MachineVision.Yolo
{
    /// <summary>
    /// The objects segmented in one image, ordered by decreasing confidence. The source image is
    /// carried alongside them so they can be visualized without a separate image stream.
    /// </summary>
    public class ObjectSegmentationCollection : Collection<ObjectSegmentation>
    {
        /// <summary>
        /// The image in which the objects were segmented.
        /// </summary>
        public IplImage Image { get; private set; }

        public ObjectSegmentationCollection(IplImage image)
        {
            Image = image;
        }
    }
}
