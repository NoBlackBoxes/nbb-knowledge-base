using Bonsai;
using OpenCV.Net;
using System;
using System.ComponentModel;
using System.Reactive.Linq;

[Combinator]
[Description("Turns a time signal into a slowly sweeping synthetic interaction point, for driving BloomTracker without a camera.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class TestSweep
{
    public IObservable<Tuple<float, Point2f[]>> Process(IObservable<float> source)
    {
        return source.Select(time =>
        {
            var x = 0.5f + 0.38f * (float)Math.Sin(time * 0.45);
            var y = 0.5f + 0.30f * (float)Math.Sin(time * 0.23 + 1.3);
            return Tuple.Create(time, new[] { new Point2f(x, y) });
        });
    }
}
