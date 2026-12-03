using Bonsai;
using Bonsai.TensorFlow.MoveNet;
using MachineVision.Yolo;
using OpenCV.Net;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reactive.Linq;

[Combinator]
[Description("Simulates a dense grid of dots on springs. Interaction points (pose keypoints or normalized points) push dots away with magnet-like repulsion; person segmentation masks displace dots around the whole silhouette. Each dot flows freely and springs back to its rest position, oscillating, when presence leaves. Emits one vertex per dot: x, y (normalized, y down), displacement, speed.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class DotField
{
    // Coarse occupancy grid used to turn segmentation masks into a smooth
    // pressure field whose gradient pushes dots away from the body.
    const int GridWidth = 96;
    const int GridHeight = 54;

    string partSource;
    string[] partNames;

    public DotField()
    {
        BodyParts = "left_wrist,right_wrist";
        Columns = 160;
        Rows = 90;
        Stiffness = 30;
        Damping = 2;
        PushRadius = 0.10f;
        PushStrength = 2;
        Aspect = 1.7778f;
        MaskPushStrength = 0.4f;
        MotionPushStrength = 0.3f;
        ExclusionStrength = 0;
        ObjectClasses = "Person";
        AgitationStrength = 6;
        HardExclusion = true;
        ReturnDamping = 5;
        MaskHold = 0.25f;
        EdgeBlur = 2;
    }

    [Description("Comma-separated pose keypoints that disturb the field, e.g. left_wrist,right_wrist.")]
    public string BodyParts { get; set; }

    [Description("Number of dot columns in the grid.")]
    public int Columns { get; set; }

    [Description("Number of dot rows in the grid.")]
    public int Rows { get; set; }

    [Description("Spring stiffness pulling each dot back to its rest position.")]
    public float Stiffness { get; set; }

    [Description("Velocity damping. Lower values give more overshoot and wobble.")]
    public float Damping { get; set; }

    [Description("Reach, in normalized canvas units, of the repulsion around an interaction point.")]
    public float PushRadius { get; set; }

    [Description("Peak strength of the magnet-like repulsion at the interaction point.")]
    public float PushStrength { get; set; }

    [Description("Canvas width divided by height, so pushes are circular on screen.")]
    public float Aspect { get; set; }

    [Description("Strength of the displacement away from a segmented silhouette.")]
    public float MaskPushStrength { get; set; }

    [Description("Extra push where the silhouette outline is moving, so a fast body shoves dots harder.")]
    public float MotionPushStrength { get; set; }

    [Description("When above zero, dots inside the silhouette are driven out entirely and pile up along its outline. Zero keeps the softer bow-wave behavior.")]
    public float ExclusionStrength { get; set; }

    [Description("Comma-separated object classes whose silhouettes displace the dots, e.g. Person or Person,CellPhone,Umbrella.")]
    public string ObjectClasses { get; set; }

    [Description("Random agitation kick where the image is moving, for the motion-energy mode.")]
    public float AgitationStrength { get; set; }

    [Description("When exclusion is active, true keeps the silhouette strictly empty: dots can never re-enter or ricochet through it. False allows the softer, springier exclusion.")]
    public bool HardExclusion { get; set; }

    [Description("Damping applied while a dot travels back toward its rest position. Higher than Damping makes the return settle with less bounce while the outward push stays lively.")]
    public float ReturnDamping { get; set; }

    [Description("Seconds the silhouette field lingers when segments go missing, so single dropped detection frames do not make the field flinch.")]
    public float MaskHold { get; set; }

    [Description("Blur radius of the silhouette field, in field cells. Smaller makes a sharper edge where dots meet the body; larger makes a wider, softer bow wave.")]
    public int EdgeBlur { get; set; }

    string[] GetPartNames()
    {
        var value = BodyParts ?? string.Empty;
        if (partNames == null || !string.Equals(value, partSource))
        {
            var split = value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < split.Length; i++) split[i] = split[i].Trim();
            partSource = value;
            partNames = split;
        }
        return partNames;
    }

    string classSource;
    List<ObjectClass> classValues;

    List<ObjectClass> GetClasses()
    {
        var value = ObjectClasses ?? string.Empty;
        if (classValues == null || !string.Equals(value, classSource))
        {
            var parsed = new List<ObjectClass>();
            var split = value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < split.Length; i++)
            {
                ObjectClass objectClass;
                if (Enum.TryParse(split[i].Trim(), true, out objectClass)) parsed.Add(objectClass);
            }
            classSource = value;
            classValues = parsed;
        }
        return classValues;
    }

    void AddParts(Pose pose, List<Point2f> points)
    {
        var image = pose.Image;
        if (image == null) return;
        float width = image.Width;
        float height = image.Height;
        var parts = GetPartNames();
        for (int i = 0; i < parts.Length; i++)
        {
            if (pose.Contains(parts[i]))
            {
                var position = pose[parts[i]].Position;
                if (!float.IsNaN(position.X) && !float.IsNaN(position.Y))
                {
                    points.Add(new Point2f(position.X / width, position.Y / height));
                }
            }
        }
    }

    class FieldState
    {
        readonly DotField owner;
        readonly int count;
        readonly float[] posX;
        readonly float[] posY;
        readonly float[] velX;
        readonly float[] velY;
        readonly float[] restX;
        readonly float[] restY;
        readonly float[] occupancy;
        readonly float[] blurTemp;
        readonly float[] field;
        readonly float[] prevField;
        readonly float[] heldField;
        readonly float[] motion;
        readonly Random random;
        float centroidX;
        float centroidY;
        float lastTime;
        bool started;

        public FieldState(DotField owner)
        {
            this.owner = owner;
            var columns = Math.Max(2, owner.Columns);
            var rows = Math.Max(2, owner.Rows);
            count = columns * rows;
            posX = new float[count];
            posY = new float[count];
            velX = new float[count];
            velY = new float[count];
            restX = new float[count];
            restY = new float[count];
            occupancy = new float[GridWidth * GridHeight];
            blurTemp = new float[GridWidth * GridHeight];
            field = new float[GridWidth * GridHeight];
            prevField = new float[GridWidth * GridHeight];
            heldField = new float[GridWidth * GridHeight];
            motion = new float[GridWidth * GridHeight];
            random = new Random();
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    var i = r * columns + c;
                    restX[i] = (c + 0.5f) / columns;
                    restY[i] = (r + 0.5f) / rows;
                    posX[i] = restX[i];
                    posY[i] = restY[i];
                }
            }
        }

        float BeginStep(float time)
        {
            float dt = 0;
            if (started) dt = Math.Min(Math.Max(time - lastTime, 0), 0.05f);
            lastTime = time;
            started = true;
            return dt;
        }

        void Integrate(int i, float fx, float fy, float dt, float damping, float returnDamping)
        {
            // A dot moving back toward its rest position gets the heavier
            // return damping, so the shove is lively but the return settles.
            var returning = velX[i] * (restX[i] - posX[i]) + velY[i] * (restY[i] - posY[i]) > 0;
            var factor = returning ? returnDamping : damping;
            velX[i] = (velX[i] + fx * dt) * factor;
            velY[i] = (velY[i] + fy * dt) * factor;
            posX[i] += velX[i] * dt;
            posY[i] += velY[i] * dt;
        }

        Mat Serialize()
        {
            var vertices = new float[count * 4];
            for (int i = 0; i < count; i++)
            {
                var dx = posX[i] - restX[i];
                var dy = posY[i] - restY[i];
                vertices[i * 4 + 0] = posX[i];
                vertices[i * 4 + 1] = posY[i];
                vertices[i * 4 + 2] = (float)Math.Sqrt(dx * dx + dy * dy);
                vertices[i * 4 + 3] = (float)Math.Sqrt(velX[i] * velX[i] + velY[i] * velY[i]);
            }
            return Mat.FromArray(vertices, count, 1, Depth.F32, 4);
        }

        public Mat Tick(float time, IList<Point2f> points)
        {
            var dt = BeginStep(time);
            var aspect = Math.Max(1e-3f, owner.Aspect);
            var radius = Math.Max(1e-3f, owner.PushRadius);
            var damping = 1 / (1 + owner.Damping * dt);
            var returnDamping = 1 / (1 + owner.ReturnDamping * dt);

            for (int i = 0; i < count; i++)
            {
                var fx = (restX[i] - posX[i]) * owner.Stiffness;
                var fy = (restY[i] - posY[i]) * owner.Stiffness;

                for (int p = 0; p < points.Count; p++)
                {
                    // Distances measured in aspect-corrected space so the
                    // push is circular on screen. Magnet-like repulsion:
                    // bounded Gaussian falloff, strongest at the point and
                    // fading smoothly, rather than clearing a circle.
                    var sx = (posX[i] - points[p].X) * aspect;
                    var sy = posY[i] - points[p].Y;
                    var distance = (float)Math.Sqrt(sx * sx + sy * sy);
                    if (distance < radius * 2 && distance > 1e-5f)
                    {
                        var sigma = radius * 0.6f;
                        var falloff = (float)Math.Exp(-(distance * distance) / (sigma * sigma));
                        var push = owner.PushStrength * falloff / distance;
                        fx += sx * push / aspect;
                        fy += sy * push;
                    }
                }

                Integrate(i, fx, fy, dt, damping, returnDamping);
            }
            return Serialize();
        }

        public Mat TickMask(float time, ObjectSegmentationCollection segments)
        {
            var dt = BeginStep(time);
            var aspect = Math.Max(1e-3f, owner.Aspect);
            var damping = 1 / (1 + owner.Damping * dt);
            var returnDamping = 1 / (1 + owner.ReturnDamping * dt);
            BuildField(segments, dt);

            var dx = 1f / GridWidth;
            var dy = 1f / GridHeight;
            for (int i = 0; i < count; i++)
            {
                var fx = (restX[i] - posX[i]) * owner.Stiffness;
                var fy = (restY[i] - posY[i]) * owner.Stiffness;

                // Push dots down the pressure gradient, away from the body,
                // harder where the outline is moving fast.
                var gradX = (Sample(field, posX[i] + dx, posY[i]) - Sample(field, posX[i] - dx, posY[i])) / (2 * dx);
                var gradY = (Sample(field, posX[i], posY[i] + dy) - Sample(field, posX[i], posY[i] - dy)) / (2 * dy);
                var push = owner.MaskPushStrength
                    + owner.MotionPushStrength * Sample(motion, posX[i], posY[i]);
                fx -= gradX * push / aspect;
                fy -= gradY * push;

                // Exclusion: inside the silhouette, drive dots out along the
                // gradient, or away from the silhouette centroid where the
                // interior is flat.
                var inside = Sample(field, posX[i], posY[i]);
                if (owner.ExclusionStrength > 0 && inside > 0.5f)
                {
                    var nx = -gradX / aspect;
                    var ny = -gradY;
                    var magnitude = (float)Math.Sqrt(nx * nx + ny * ny);
                    if (magnitude < 0.1f)
                    {
                        nx = (posX[i] - centroidX) * aspect;
                        ny = posY[i] - centroidY;
                        magnitude = (float)Math.Sqrt(nx * nx + ny * ny);
                    }
                    if (magnitude > 1e-5f)
                    {
                        var drive = owner.ExclusionStrength * (inside - 0.5f) * 2;
                        fx += nx / magnitude * drive / aspect;
                        fy += ny / magnitude * drive;
                    }
                }

                Integrate(i, fx, fy, dt, damping, returnDamping);
                if (owner.ExclusionStrength > 0 && owner.HardExclusion) EnforceExclusion(i, aspect);
            }
            return Serialize();
        }

        // Hard constraint for exclusion mode: a dot may never remain inside
        // the silhouette. Inward velocity is cancelled (the tangential part
        // is kept, so dots slide along the outline) and the position is
        // stepped outward until clear.
        void EnforceExclusion(int i, float aspect)
        {
            var dx = 1f / GridWidth;
            var dy = 1f / GridHeight;
            var guard = 0;
            while (Sample(field, posX[i], posY[i]) > 0.5f && guard < 32)
            {
                guard++;
                var gradX = (Sample(field, posX[i] + dx, posY[i]) - Sample(field, posX[i] - dx, posY[i])) / (2 * dx);
                var gradY = (Sample(field, posX[i], posY[i] + dy) - Sample(field, posX[i], posY[i] - dy)) / (2 * dy);
                var nx = -gradX / aspect;
                var ny = -gradY;
                var magnitude = (float)Math.Sqrt(nx * nx + ny * ny);
                if (magnitude < 1e-3f)
                {
                    nx = (posX[i] - centroidX) * aspect;
                    ny = posY[i] - centroidY;
                    magnitude = (float)Math.Sqrt(nx * nx + ny * ny);
                    if (magnitude < 1e-5f) break;
                }
                nx /= magnitude;
                ny /= magnitude;
                if (guard == 1)
                {
                    var inward = velX[i] * nx + velY[i] * ny;
                    if (inward < 0)
                    {
                        velX[i] -= inward * nx;
                        velY[i] -= inward * ny;
                    }
                }
                posX[i] += nx * 0.008f;
                posY[i] += ny * 0.008f;
            }
            posX[i] = Math.Min(Math.Max(posX[i], 0), 1);
            posY[i] = Math.Min(Math.Max(posY[i], 0), 1);
        }

        public Mat TickMaskMotion(float time, ObjectSegmentationCollection segments, float energy)
        {
            // The overall motion energy (a 0..1 scalar computed and rescaled
            // in the workflow, like loudness) scales how much the
            // silhouette-displaced dots seethe.
            energy = Math.Min(1, Math.Max(0, energy));

            var dt = BeginStep(time);
            var aspect = Math.Max(1e-3f, owner.Aspect);
            var damping = 1 / (1 + owner.Damping * dt);
            var returnDamping = 1 / (1 + owner.ReturnDamping * dt);
            BuildField(segments, dt);

            var dx = 1f / GridWidth;
            var dy = 1f / GridHeight;
            for (int i = 0; i < count; i++)
            {
                var fx = (restX[i] - posX[i]) * owner.Stiffness;
                var fy = (restY[i] - posY[i]) * owner.Stiffness;

                var gradX = (Sample(field, posX[i] + dx, posY[i]) - Sample(field, posX[i] - dx, posY[i])) / (2 * dx);
                var gradY = (Sample(field, posX[i], posY[i] + dy) - Sample(field, posX[i], posY[i] - dy)) / (2 * dy);
                var push = owner.MaskPushStrength
                    + owner.MotionPushStrength * Sample(motion, posX[i], posY[i]);
                fx -= gradX * push / aspect;
                fy -= gradY * push;

                // Displaced dots pick up random agitation scaled by the
                // overall motion energy.
                var dispX = posX[i] - restX[i];
                var dispY = posY[i] - restY[i];
                var displaced = Math.Min(1, (float)Math.Sqrt(dispX * dispX + dispY * dispY) * 12);
                if (displaced > 0.05f && energy > 0.01f)
                {
                    var kick = owner.AgitationStrength * energy * displaced;
                    fx += ((float)random.NextDouble() - 0.5f) * 2 * kick;
                    fy += ((float)random.NextDouble() - 0.5f) * 2 * kick;
                }

                Integrate(i, fx, fy, dt, damping, returnDamping);
                if (owner.ExclusionStrength > 0 && owner.HardExclusion) EnforceExclusion(i, aspect);
            }
            return Serialize();
        }

        public Mat TickMotion(float time, IplImage motionImage)
        {
            var dt = BeginStep(time);
            var aspect = Math.Max(1e-3f, owner.Aspect);
            var damping = 1 / (1 + owner.Damping * dt);
            var returnDamping = 1 / (1 + owner.ReturnDamping * dt);
            BuildMotionField(motionImage, dt);

            var dx = 1f / GridWidth;
            var dy = 1f / GridHeight;
            for (int i = 0; i < count; i++)
            {
                var fx = (restX[i] - posX[i]) * owner.Stiffness;
                var fy = (restY[i] - posY[i]) * owner.Stiffness;

                var energy = Sample(field, posX[i], posY[i]);
                if (energy > 0.02f)
                {
                    // Displacement away from the motion, plus a random
                    // agitation kick that makes moving regions seethe.
                    var gradX = (Sample(field, posX[i] + dx, posY[i]) - Sample(field, posX[i] - dx, posY[i])) / (2 * dx);
                    var gradY = (Sample(field, posX[i], posY[i] + dy) - Sample(field, posX[i], posY[i] - dy)) / (2 * dy);
                    fx -= gradX * owner.MaskPushStrength / aspect;
                    fy -= gradY * owner.MaskPushStrength;
                    fx += ((float)random.NextDouble() - 0.5f) * 2 * owner.AgitationStrength * energy;
                    fy += ((float)random.NextDouble() - 0.5f) * 2 * owner.AgitationStrength * energy;
                }

                Integrate(i, fx, fy, dt, damping, returnDamping);
            }
            return Serialize();
        }

        void BuildMotionField(IplImage motionImage, float dt)
        {
            Array.Clear(occupancy, 0, occupancy.Length);
            if (motionImage != null)
            {
                for (int gy = 0; gy < GridHeight; gy++)
                {
                    var py = (int)((gy + 0.5f) / GridHeight * motionImage.Height);
                    for (int gx = 0; gx < GridWidth; gx++)
                    {
                        var px = (int)((gx + 0.5f) / GridWidth * motionImage.Width);
                        occupancy[gy * GridWidth + gx] = (float)(motionImage[py, px].Val0 / 255.0);
                    }
                }
            }
            BoxBlur(occupancy, field, Math.Min(Math.Max(owner.EdgeBlur, 1), 8));

            // Temporal smoothing so single-frame flicker does not kick dots.
            var blend = Math.Min(1, dt * 10);
            for (int i = 0; i < field.Length; i++)
            {
                prevField[i] = prevField[i] + (field[i] - prevField[i]) * blend;
                field[i] = prevField[i];
            }
        }

        void BuildField(ObjectSegmentationCollection segments, float dt)
        {
            Array.Clear(occupancy, 0, occupancy.Length);
            var classes = owner.GetClasses();
            var image = segments.Image;
            if (image != null)
            {
                foreach (var segment in segments)
                {
                    if (!classes.Contains(segment.Detection.ObjectClass)) continue;
                    var mask = segment.Mask;
                    if (mask == null) continue;
                    for (int gy = 0; gy < GridHeight; gy++)
                    {
                        var py = (int)((gy + 0.5f) / GridHeight * mask.Height);
                        for (int gx = 0; gx < GridWidth; gx++)
                        {
                            var index = gy * GridWidth + gx;
                            if (occupancy[index] > 0) continue;
                            var px = (int)((gx + 0.5f) / GridWidth * mask.Width);
                            if (mask[py, px].Val0 > 0) occupancy[index] = 1;
                        }
                    }
                }
            }

            // Centroid of the occupied cells, used as an escape direction for
            // dots deep inside a silhouette where the field is flat.
            float sumX = 0, sumY = 0, total = 0;
            for (int gy = 0; gy < GridHeight; gy++)
            {
                for (int gx = 0; gx < GridWidth; gx++)
                {
                    var value = occupancy[gy * GridWidth + gx];
                    if (value <= 0) continue;
                    sumX += (gx + 0.5f) / GridWidth;
                    sumY += (gy + 0.5f) / GridHeight;
                    total += 1;
                }
            }
            if (total > 0)
            {
                centroidX = sumX / total;
                centroidY = sumY / total;
            }

            // Two box-blur passes make a smooth hill whose gradient reaches
            // beyond the silhouette outline. The radius sets edge sharpness.
            var radius = Math.Min(Math.Max(owner.EdgeBlur, 1), 8);
            BoxBlur(occupancy, field, radius);
            BoxBlur(field, field, radius);

            // The held field decays over MaskHold seconds instead of
            // vanishing, so a dropped detection frame does not make the
            // field flinch. The rate of change of the held field marks
            // where the outline is moving.
            var hold = owner.MaskHold > 1e-3f
                ? (float)Math.Exp(-dt / owner.MaskHold)
                : 0;
            var inverseDt = dt > 1e-4f ? 1 / dt : 0;
            for (int i = 0; i < field.Length; i++)
            {
                var held = Math.Max(field[i], heldField[i] * hold);
                heldField[i] = held;
                field[i] = held;
                var change = (held - prevField[i]) * inverseDt;
                motion[i] = change > 0 ? change : 0;
                prevField[i] = held;
            }
        }

        void BoxBlur(float[] source, float[] destination, int radius)
        {
            var norm = 1f / (2 * radius + 1);
            for (int y = 0; y < GridHeight; y++)
            {
                for (int x = 0; x < GridWidth; x++)
                {
                    float sum = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        var sx = Math.Min(Math.Max(x + k, 0), GridWidth - 1);
                        sum += source[y * GridWidth + sx];
                    }
                    blurTemp[y * GridWidth + x] = sum * norm;
                }
            }
            for (int x = 0; x < GridWidth; x++)
            {
                for (int y = 0; y < GridHeight; y++)
                {
                    float sum = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        var sy = Math.Min(Math.Max(y + k, 0), GridHeight - 1);
                        sum += blurTemp[sy * GridWidth + x];
                    }
                    destination[y * GridWidth + x] = sum * norm;
                }
            }
        }

        float Sample(float[] grid, float x, float y)
        {
            var gx = x * GridWidth - 0.5f;
            var gy = y * GridHeight - 0.5f;
            var x0 = (int)Math.Floor(gx);
            var y0 = (int)Math.Floor(gy);
            var tx = gx - x0;
            var ty = gy - y0;
            var x1 = Math.Min(Math.Max(x0 + 1, 0), GridWidth - 1);
            var y1 = Math.Min(Math.Max(y0 + 1, 0), GridHeight - 1);
            x0 = Math.Min(Math.Max(x0, 0), GridWidth - 1);
            y0 = Math.Min(Math.Max(y0, 0), GridHeight - 1);
            var top = grid[y0 * GridWidth + x0] * (1 - tx) + grid[y0 * GridWidth + x1] * tx;
            var bottom = grid[y1 * GridWidth + x0] * (1 - tx) + grid[y1 * GridWidth + x1] * tx;
            return top * (1 - ty) + bottom * ty;
        }
    }

    public IObservable<Mat> Process(IObservable<Tuple<float, Point2f[]>> source)
    {
        return Observable.Defer(() =>
        {
            var state = new FieldState(this);
            return source.Select(input => state.Tick(input.Item1, input.Item2));
        });
    }

    public IObservable<Mat> Process(IObservable<Tuple<float, Pose>> source)
    {
        return Observable.Defer(() =>
        {
            var state = new FieldState(this);
            var points = new List<Point2f>();
            return source.Select(input =>
            {
                points.Clear();
                AddParts(input.Item2, points);
                return state.Tick(input.Item1, points);
            });
        });
    }

    public IObservable<Mat> Process(IObservable<Tuple<float, ObjectSegmentationCollection>> source)
    {
        return Observable.Defer(() =>
        {
            var state = new FieldState(this);
            return source.Select(input => state.TickMask(input.Item1, input.Item2));
        });
    }

    public IObservable<Mat> Process(IObservable<Tuple<float, IplImage>> source)
    {
        return Observable.Defer(() =>
        {
            var state = new FieldState(this);
            return source.Select(input => state.TickMotion(input.Item1, input.Item2));
        });
    }

    public IObservable<Mat> Process(IObservable<Tuple<Tuple<float, ObjectSegmentationCollection>, float>> source)
    {
        return Observable.Defer(() =>
        {
            var state = new FieldState(this);
            return source.Select(input =>
                state.TickMaskMotion(input.Item1.Item1, input.Item1.Item2, input.Item2));
        });
    }
}


