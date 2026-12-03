// Ported from Bonsai.Yolo 0.1.0-rc.1, Copyright (c) Bonsai Foundation CIC and Contributors.
// MIT licence, see LICENSE-Bonsai.Yolo.txt next to this file.
// Changed: namespace and C# 5 syntax. The detection operator, the visualizers and the drawing
// types of the package are not included, because the demo does not use them.

using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using OpenCV.Net;

namespace MachineVision.Yolo
{
    /// <summary>
    /// Runs a YOLO instance segmentation model exported to ONNX on each image and emits the detected
    /// objects with the mask of each one. The model is run and decoded as for detection, but every
    /// anchor carries one coefficient per mask prototype after the class scores, and a second output
    /// holds the prototypes themselves. The mask of an object is the sum of the prototypes weighted by
    /// its coefficients, cropped to its box and scaled up to the pixel coordinates of the input image.
    /// </summary>
    [Combinator]
    [DefaultProperty("ModelPath")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    [Description("Runs a YOLO instance segmentation model exported to ONNX on each image and emits the detected objects with the mask of each one.")]
    public class YoloSegment
    {
        private ExecutionProvider executionProvider;

        private float confidenceThreshold = 0.5f;

        private float iouThreshold = 0.5f;

        private float maskThreshold = 0.5f;

        [FileNameFilter("ONNX models (*.onnx)|*.onnx|All files (*.*)|*.*")]
        [Editor("Bonsai.Design.OpenFileNameEditor, Bonsai.Design", "System.Drawing.Design.UITypeEditor, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a")]
        [Description("The path to the ONNX model file.")]
        public string ModelPath { get; set; }

        [Description("The execution provider used to run the model. CUDA and TensorRT require the GPU build of ONNX Runtime.")]
        public ExecutionProvider ExecutionProvider
        {
            get { return executionProvider; }
            set { executionProvider = value; }
        }

        [Description("The index of the GPU used by the CUDA and TensorRT execution providers.")]
        public int DeviceId { get; set; }

        [Range(0, 1)]
        [Editor("Bonsai.Design.SliderEditor, Bonsai.Design", "System.Drawing.Design.UITypeEditor, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a")]
        [Description("The minimum class score for a candidate box to be kept.")]
        public float ConfidenceThreshold
        {
            get { return confidenceThreshold; }
            set { confidenceThreshold = value; }
        }

        [Range(0, 1)]
        [Editor("Bonsai.Design.SliderEditor, Bonsai.Design", "System.Drawing.Design.UITypeEditor, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a")]
        [Description("The intersection-over-union above which a box overlapping a more confident one is suppressed.")]
        public float IouThreshold
        {
            get { return iouThreshold; }
            set { iouThreshold = value; }
        }

        [Range(0, 1)]
        [Editor("Bonsai.Design.SliderEditor, Bonsai.Design", "System.Drawing.Design.UITypeEditor, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a")]
        [Description("The minimum score for a pixel to be included in the mask of an object. Lower values grow the mask outwards.")]
        public float MaskThreshold
        {
            get { return maskThreshold; }
            set { maskThreshold = value; }
        }

        public IObservable<ObjectSegmentationCollection> Process(IObservable<IplImage> source)
        {
            return Observable.Using(
                () => new YoloSegmenter(ModelPath, ExecutionProvider, DeviceId),
                segmenter => source.Select(image => segmenter.Segment(image, ConfidenceThreshold, IouThreshold, MaskThreshold)));
        }
    }
}
