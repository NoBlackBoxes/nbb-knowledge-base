// Ported from Bonsai.Yolo 0.1.0-rc.1, Copyright (c) Bonsai Foundation CIC and Contributors.
// MIT licence, see LICENSE-Bonsai.Yolo.txt next to this file.
// Changed: namespace only.

namespace MachineVision.Yolo
{
    /// <summary>
    /// The ONNX Runtime execution provider used to run the model. Values from <see cref="Cuda"/>
    /// upwards require the GPU build of the ONNX Runtime native library.
    /// </summary>
    public enum ExecutionProvider
    {
        Cpu,
        Cuda,
        TensorRT
    }
}
