# Audio-reactive Pulse sample

Keep a musical effect in a live 3D group even when a distant, static part of the scan is prepared as a depth backdrop. This optional component works with the buffered Pulse path and Unity audio. It does not need a microphone or a third-party plugin.

## Setup

1. Install the SplatXRToolkit package. Copy only `SplatAudioPulse.cs` into a runtime folder under your Unity project's Assets. If the folder uses an assembly definition, add a reference to `SplatXRToolkit.Runtime`. The Unity Audio module is required.
2. Select a dedicated live group with a MeshRenderer, BaseRendererSplatXR and the `SplatXR/SplatEffectPulse` material. Add **Splat Audio Pulse** to the same object. Assign the material before enabling the component. Use one controller per group.
3. Set **Peak** before enabling. The default 1.6 matches the tested pulse. The component uses a private material instance and restores the original on disable if no one else replaced it.
4. Either assign a playing **Audio Source** to **Source**, or leave **Source** empty and call `SetLevel(float)` from your own main-thread controller. Use zero for rest and one for the full pulse. An active audio source drives the level each update. This component never starts or stops playback.
5. Optionally assign **Backdrop** to lift its global brightness by up to **Backdrop Lift** times the initial intensity. Assign it before enabling and keep only one writer on that intensity. The baseline is restored when the component is disabled.

The audio follower reads 512 samples per channel, using both output channels for a stereo clip on a stereo device. It combines energy, so signals of opposite polarity do not cancel. Adjust **Noise Floor** and **Sensitivity** for the clip. **Attack Seconds** and **Release Seconds** are exponential time constants. Unity's [GetOutputData](https://docs.unity3d.com/6000.1/Documentation/ScriptReference/AudioSource.GetOutputData.html) needs an initial history window. Use an existing clock or sequencer with SetLevel for timed cues.

## Why the phase changes

The Pulse shader multiplies its amplitude by the sine of the phase in turns. Mapping the normalized level to the first quarter of the wave gives linear displacement while keeping the maximum culling envelope unchanged. Changing the amplitude each frame would invalidate the renderer's motion comparison. The idle state turns the effect off to restore opacity. Small positive levels can still show the shader's change in opacity at onset. Switching between active and idle, changing the camera or changing the object can trigger a new selection.

## Validation

Tested with the built-in pipeline, Unity 6000.1.17f1 and Vulkan Play Mode on a PC. A separate 3D group was driven through 90 strictly positive level updates with a stationary camera. The selection start timestamp stayed unchanged and the output at zero matched the original image. A separate render of a generated stereo clip with a 220 Hz tone on the right channel alone drove the effect and returned to zero after stopping. The test also checked material replacement and restoration of the backdrop intensity.

For the motion check, both live groups remained submitted for 180 camera updates with a varying level and a wider 110-degree baked backdrop. Wider captures trade memory for angular coverage. They cannot reconstruct missing views. Test stereo motion, occlusion between separately sorted groups and total frame time on the intended device. This sample makes no claim about application frame rate.
