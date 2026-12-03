// Ported from Bonsai.Yolo 0.1.0-rc.1, Copyright (c) Bonsai Foundation CIC and Contributors.
// MIT licence, see LICENSE-Bonsai.Yolo.txt next to this file.
// Changed: namespace, C# 5 syntax, and array-based tensor access. The input and the outputs are
// bound to pinned arrays created once, because the span-based tensor API does not compile in C# 5.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCV.Net;

namespace MachineVision.Yolo
{
    /// <summary>
    /// Owns the inference session and the input buffers of one subscription, and runs the model on an
    /// image. Each image is letterboxed to the model input size and converted to planar RGB in the
    /// unit range directly into the input tensor: the tensor is backed by a pinned array over which
    /// one Mat per colour plane is mapped, so the image is scaled into tensor memory by OpenCV without
    /// an intermediate floating-point image. What the model predicts is not interpreted here; derived
    /// classes read the outputs of each frame and report whatever their task reports.
    /// </summary>
    internal abstract class YoloInference : IDisposable
    {
        /// <summary>
        /// The mapping from image to model input coordinates: the image is scaled by <see cref="Scale"/>
        /// and then offset by the padding that centres it in the letterbox.
        /// </summary>
        protected struct Transform
        {
            public float Scale;

            public int PadX;

            public int PadY;
        }

        /// <summary>
        /// A single-precision tensor output of the model. ONNX Runtime writes it into a pinned array
        /// on every run, so its values can be read as an array and mapped by OpenCV without a copy.
        /// </summary>
        protected sealed class OutputBuffer
        {
            public string Name;

            public int[] Dimensions;

            public float[] Data;

            public GCHandle Handle;

            public OrtValue Value;

            /// <summary>
            /// The address of the first value of the pinned array.
            /// </summary>
            public IntPtr Pointer
            {
                get { return Handle.AddrOfPinnedObject(); }
            }
        }

        private const int DefaultInputSize = 640;

        private const byte PaddingValue = 114;

        private readonly InferenceSession session;

        private readonly RunOptions runOptions;

        private readonly List<string> inputNames;

        private readonly List<OrtValue> inputValues;

        private readonly GCHandle inputHandle;

        private readonly OutputBuffer[] outputs;

        private readonly List<string> outputNames;

        private readonly List<OrtValue> outputValues;

        private readonly Mat[] planes;

        private readonly IplImage[] planeTemp;

        private readonly IplImage letterbox;

        private readonly object gate = new object();

        protected readonly int inputWidth;

        protected readonly int inputHeight;

        private IplImage colorTemp;

        private bool disposed;

        protected YoloInference(string modelPath, ExecutionProvider provider, int deviceId)
        {
            if (string.IsNullOrEmpty(modelPath))
            {
                throw new InvalidOperationException("A valid ONNX model path must be specified.");
            }
            using (SessionOptions sessionOptions = new SessionOptions())
            {
                if (provider == ExecutionProvider.TensorRT)
                {
                    sessionOptions.AppendExecutionProvider_Tensorrt(deviceId);
                }
                if (provider >= ExecutionProvider.Cuda)
                {
                    sessionOptions.AppendExecutionProvider_CUDA(deviceId);
                }
                session = new InferenceSession(modelPath, sessionOptions);
            }
            try
            {
                KeyValuePair<string, NodeMetadata> input = session.InputMetadata.First();
                int[] dimensions = input.Value.Dimensions;
                if (dimensions.Length != 4 || dimensions[1] != 3)
                {
                    throw new InvalidOperationException(string.Format("The model input '{0}' must have shape [1, 3, height, width], but has shape [{1}].", input.Key, string.Join(", ", dimensions)));
                }
                inputHeight = dimensions[2] > 0 ? dimensions[2] : DefaultInputSize;
                inputWidth = dimensions[3] > 0 ? dimensions[3] : DefaultInputSize;
                int planeSize = inputWidth * inputHeight;
                float[] inputData = new float[3 * planeSize];
                inputHandle = GCHandle.Alloc(inputData, GCHandleType.Pinned);
                IntPtr inputPointer = inputHandle.AddrOfPinnedObject();
                runOptions = new RunOptions();
                inputNames = new List<string> { input.Key };
                inputValues = new List<OrtValue>
                {
                    CreateTensorValue(inputPointer, inputData.Length, new long[] { 1, 3, inputHeight, inputWidth })
                };
                planes = new Mat[3];
                for (int i = 0; i < planes.Length; i++)
                {
                    planes[i] = new Mat(inputHeight, inputWidth, Depth.F32, 1, inputPointer + i * planeSize * 4);
                }
                Size size = new Size(inputWidth, inputHeight);
                planeTemp = new IplImage[3];
                for (int j = 0; j < planeTemp.Length; j++)
                {
                    planeTemp[j] = new IplImage(size, IplDepth.U8, 1);
                }
                letterbox = new IplImage(size, IplDepth.U8, 3);

                outputs = CreateOutputs();
                outputNames = new List<string>();
                outputValues = new List<OrtValue>();
                foreach (OutputBuffer output in outputs)
                {
                    outputNames.Add(output.Name);
                    outputValues.Add(output.Value);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static OrtValue CreateTensorValue(IntPtr data, int length, long[] shape)
        {
            return OrtValue.CreateTensorValueWithData(OrtMemoryInfo.DefaultInstance, TensorElementType.Float, shape, data, (long)length * sizeof(float));
        }

        /// <summary>
        /// Binds every single-precision tensor output of the model to a pinned array. The input size
        /// is fixed once the session is created, so the output shapes are too. Shapes the model leaves
        /// open are found by running it once on the blank input.
        /// </summary>
        private OutputBuffer[] CreateOutputs()
        {
            List<string> names = new List<string>();
            List<int[]> shapes = new List<int[]>();
            bool open = false;
            foreach (KeyValuePair<string, NodeMetadata> output in session.OutputMetadata)
            {
                if (!output.Value.IsTensor || output.Value.ElementDataType != TensorElementType.Float)
                {
                    continue;
                }
                int[] shape = (int[])output.Value.Dimensions.Clone();
                names.Add(output.Key);
                shapes.Add(shape);
                if (shape.Any(dimension => dimension <= 0))
                {
                    open = true;
                }
            }
            if (open && names.Count > 0)
            {
                using (IDisposableReadOnlyCollection<OrtValue> results = session.Run(runOptions, inputNames, inputValues, names))
                {
                    int index = 0;
                    foreach (OrtValue result in results)
                    {
                        long[] shape = result.GetTensorTypeAndShape().Shape;
                        shapes[index++] = shape.Select(dimension => (int)dimension).ToArray();
                    }
                }
            }

            OutputBuffer[] buffers = new OutputBuffer[names.Count];
            for (int i = 0; i < buffers.Length; i++)
            {
                int[] shape = shapes[i];
                int length = 1;
                foreach (int dimension in shape)
                {
                    length *= dimension;
                }
                OutputBuffer buffer = new OutputBuffer();
                buffer.Name = names[i];
                buffer.Dimensions = shape;
                buffer.Data = new float[length];
                buffer.Handle = GCHandle.Alloc(buffer.Data, GCHandleType.Pinned);
                buffers[i] = buffer;
                buffer.Value = CreateTensorValue(buffer.Pointer, length, shape.Select(dimension => (long)dimension).ToArray());
            }
            return buffers;
        }

        /// <summary>
        /// Runs the model on an image and calls <paramref name="readResults"/> with the model outputs
        /// and the transform that maps the image onto the model input. The output arrays are written
        /// again on the next run, so anything still needed afterwards must be copied out of them.
        /// Nothing is read for an empty image or after disposal, and the callback does not run.
        /// </summary>
        protected void Run(IplImage image, Action<OutputBuffer[], Transform> readResults)
        {
            if (image == null || image.Width == 0 || image.Height == 0)
            {
                return;
            }
            if (image.Depth != IplDepth.U8)
            {
                throw new InvalidOperationException("The input image must have 8-bit unsigned pixels.");
            }
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }
                Transform transform = Preprocess(image);
                session.Run(runOptions, inputNames, inputValues, outputNames, outputValues);
                readResults(outputs, transform);
            }
        }

        private Transform Preprocess(IplImage image)
        {
            IplImage color = EnsureColorFormat(image);
            float scale = Math.Min((float)inputWidth / (float)color.Width, (float)inputHeight / (float)color.Height);
            int width = Math.Max(1, (int)Math.Round((float)color.Width * scale));
            int height = Math.Max(1, (int)Math.Round((float)color.Height * scale));
            int padX = (inputWidth - width) / 2;
            int padY = (inputHeight - height) / 2;
            letterbox.Set(Scalar.All(PaddingValue));
            using (IplImage destination = letterbox.GetSubRect(new Rect(padX, padY, width, height)))
            {
                CV.Resize(color, destination);
            }
            CV.Split(letterbox, planeTemp[0], planeTemp[1], planeTemp[2], null);
            for (int i = 0; i < planes.Length; i++)
            {
                CV.ConvertScale(planeTemp[2 - i], planes[i], 1.0 / 255.0);
            }
            Transform transform = new Transform();
            transform.Scale = scale;
            transform.PadX = padX;
            transform.PadY = padY;
            return transform;
        }

        private IplImage EnsureColorFormat(IplImage image)
        {
            if (image.Channels == 3)
            {
                return image;
            }
            ColorConversion code;
            switch (image.Channels)
            {
                case 1:
                    code = ColorConversion.Gray2Bgr;
                    break;
                case 4:
                    code = ColorConversion.Bgra2Bgr;
                    break;
                default:
                    throw new InvalidOperationException(string.Format("Images with {0} channels are not supported.", image.Channels));
            }
            if (colorTemp == null)
            {
                colorTemp = new IplImage(image.Size, IplDepth.U8, 3);
            }
            else if (colorTemp.Size != image.Size)
            {
                colorTemp.Dispose();
                colorTemp = new IplImage(image.Size, IplDepth.U8, 3);
            }
            CV.CvtColor(image, colorTemp, code);
            return colorTemp;
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (!disposed)
                {
                    disposed = true;
                    Release();
                }
            }
        }

        protected virtual void Release()
        {
            if (session != null)
            {
                session.Dispose();
            }
            if (runOptions != null)
            {
                runOptions.Dispose();
            }
            if (inputValues != null)
            {
                foreach (OrtValue value in inputValues)
                {
                    value.Dispose();
                }
            }
            if (outputs != null)
            {
                foreach (OutputBuffer output in outputs)
                {
                    if (output.Value != null)
                    {
                        output.Value.Dispose();
                    }
                    if (output.Handle.IsAllocated)
                    {
                        output.Handle.Free();
                    }
                }
            }
            if (planes != null)
            {
                foreach (Mat mat in planes)
                {
                    if (mat != null)
                    {
                        mat.Dispose();
                    }
                }
            }
            if (planeTemp != null)
            {
                foreach (IplImage plane in planeTemp)
                {
                    if (plane != null)
                    {
                        plane.Dispose();
                    }
                }
            }
            if (letterbox != null)
            {
                letterbox.Dispose();
            }
            if (colorTemp != null)
            {
                colorTemp.Dispose();
            }
            if (inputHandle.IsAllocated)
            {
                inputHandle.Free();
            }
        }
    }
}
