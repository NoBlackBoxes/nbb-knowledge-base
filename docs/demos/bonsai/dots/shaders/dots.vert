#version 400

// One vertex per dot: x, y (normalized, y down), displacement, speed.
layout(location = 0) in vec4 state;

uniform float pointSize = 7.0;      // rest size of a dot, in pixels
uniform float sizeBoost = 9.0;      // extra size when fully disturbed

out float disturbance;

void main()
{
    vec2 ndc = vec2(state.x * 2.0 - 1.0, (1.0 - state.y) * 2.0 - 1.0);
    gl_Position = vec4(ndc, 0.0, 1.0);
    disturbance = clamp(state.z * 6.0 + state.w * 1.2, 0.0, 1.0);
    gl_PointSize = pointSize + disturbance * sizeBoost;
}
