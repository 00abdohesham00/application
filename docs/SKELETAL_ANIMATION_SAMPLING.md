# Neutral skeletal animation sampling

Porting Studio now includes `SkeletalAnimationSampler`, an engine-neutral evaluator for the application's validated skeletal interchange clips.

## Evaluation behavior

- Input is a neutral `SkeletalAnimationClip`, a complete caller-supplied local-space bind pose in joint-index order, and a sample time in seconds.
- Every bind-pose transform is validated before evaluation. The clip is validated against the bind-pose joint count using the existing bounded animation validator.
- Tracked joints are evaluated by locating the surrounding keyframes with binary search.
- Translation and scale are linearly interpolated.
- Rotation uses normalized shortest-path quaternion spherical interpolation.
- A track is held at its first or last key when the requested time falls outside that track's key range.
- Untracked joints retain their exact supplied bind-pose transforms.
- Clamp mode bounds the requested time to the clip duration. Loop mode wraps positive or negative times into the clip duration.
- Cancellation is checked during bind-pose validation, clip validation, track evaluation and before returning the pose.

## Scope and limitations

This is a deterministic neutral-space sampling primitive useful for preview, conversion validation and future runtime adapters. It does not decode proprietary PS4 animation formats, infer game-specific loop flags or timing, retarget between different skeletons, blend animation layers, evaluate additive animation, apply root motion, compress tracks, or produce a native Xbox 360 animation/controller resource. The caller must supply the correct bind pose and choose clamp or loop behavior deliberately.
