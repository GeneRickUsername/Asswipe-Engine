// The lights that shine into the lens (Glare in PictureEffectsPass.cs).
struct Light {
    vec4 at;    // xyz where it is, w how big (m)
    vec4 light; // rgb its glare, w how wide that is (share of the picture's height)
    vec4 seen;  // glare_sight.comp: xy where in the picture, z how much of it isn't hidden, w how big (share of the height)
};
layout(std430, set = 0, binding = 6) buffer Glares { ivec4 count; Light lights[]; } u_Glares;
