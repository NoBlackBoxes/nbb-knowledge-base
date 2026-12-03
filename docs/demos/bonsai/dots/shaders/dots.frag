#version 400

// Soft circular point sprite. Calm dots are dim and cool; disturbed dots
// grow brighter and warmer. Additive blending so overlapping dots add.
in float disturbance;
out vec4 fragColor;

uniform vec3 restColor = vec3(0.16, 0.20, 0.30);
uniform vec3 activeColor = vec3(0.35, 0.80, 1.00);

// When a workflow updates this (0 quiet .. 1 loud), the brightness of
// displaced dots follows the sound; calm dots are unaffected. The default
// keeps variants without audio at full brightness.
uniform float loudness = 0.72;

// Hue rotation in turns (0 none, 0.5 half way round the colour wheel).
// A workflow can drive this from volume; the default leaves colours as
// they are for every other variant.
uniform float hueShift = 0.0;

// Rotates a colour about the grey axis, which turns its hue while keeping
// its overall brightness roughly the same.
vec3 rotateHue(vec3 color, float turns)
{
    const vec3 axis = vec3(0.57735);
    float angle = turns * 6.2831853;
    float c = cos(angle);
    float s = sin(angle);
    return color * c + cross(axis, color) * s + axis * dot(axis, color) * (1.0 - c);
}

void main()
{
    vec2 pc = gl_PointCoord * 2.0 - 1.0;
    float r2 = dot(pc, pc);
    if (r2 > 1.0) discard;
    float softness = 1.0 - smoothstep(0.5, 1.0, r2);
    vec3 color = mix(restColor, activeColor, disturbance);
    color = max(rotateHue(color, hueShift), 0.0);
    color *= mix(1.0, 0.35 + 1.8 * loudness, disturbance);
    fragColor = vec4(color, softness * (0.7 + 0.3 * disturbance));
}
