// Per-eye copy of the opaque scene, like the game's PostProcessOpaque does for the desktop camera.
// The game's water/glass shaders refract _PlayfulGrabTexture / _BlurredScene / _DownsampleScene and read
// _PlayfulDepthTexture. Only the desktop camera produced them, so in VR the water showed a ghost of the desktop
// picture (Lucky included), placed differently in each eye. Each VR eye now makes its own after its opaque pass;
// OwnVR puts the desktop camera's textures back afterwards.
using UnityEngine;

namespace NSLTVR
{
    internal class OwnOpaqueGrab : MonoBehaviour
    {
        private RenderTexture _grab, _small;
        internal static int Logs;

        [ImageEffectOpaque]
        private void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (src == null || dst == null) return;

            // Reuse the existing textures whenever size AND format match: recreating a
            // RenderTexture forces a GPU allocation + re-upload of its state, and the
            // steady-state path (same eye resolution, same source format) should never
            // allocate. Format is checked too, not just dimensions, so a source-format
            // change (e.g. depth/MSAA target swap) cannot leave a stale-format texture
            // being blitted into.
            if (_grab == null || _grab.width != src.width || _grab.height != src.height || _grab.format != src.format)
                _grab = CreateGrab(_grab, src.width, src.height, src.format, "NSLTVR_EyeGrab");

            int sw = Mathf.Max(16, src.width / 4), sh = Mathf.Max(16, src.height / 4);
            if (_small == null || _small.width != sw || _small.height != sh || _small.format != src.format)
                _small = CreateGrab(_small, sw, sh, src.format, "NSLTVR_EyeGrabSmall");

            // Three blits, all with the built-in copy shader (no material allocation):
            // full-res grab, quarter-res downsample, and the mandatory src->dst pass.
            // The downsample reads src directly (not _grab) so the GPU samples the
            // source once at quarter resolution instead of re-reading a full-res copy.
            // The final pass must stay src->dst: _grab->dst would cost the same fill
            // (one full-res read + one full-res write) while adding a read of _grab.
            Graphics.Blit(src, _grab);
            Graphics.Blit(src, _small);   // quarter size, bilinear: stands in for the game's blurred/downsampled copies

            // Skip a SetGlobalTexture only when the live global already holds
            // this eye's texture. No cached flag: OwnVR restores the desktop
            // camera's globals after both eyes render and the other eye
            // overwrites them between passes, so a per-instance "already set"
            // flag would leave the transparent pass reading the wrong eye's
            // (or desktop's) texture. Reading the live global each pass keeps
            // the per-eye semantics exact while avoiding redundant binds when
            // the same eye renders twice in a row (e.g. a re-rendered frame).
            if (Shader.GetGlobalTexture("_PlayfulGrabTexture") != _grab)
                Shader.SetGlobalTexture("_PlayfulGrabTexture", _grab);
            if (Shader.GetGlobalTexture("_DownsampleScene") != _small)
                Shader.SetGlobalTexture("_DownsampleScene", _small);
            if (Shader.GetGlobalTexture("_BlurredScene") != _small)
                Shader.SetGlobalTexture("_BlurredScene", _small);
            var depth = Shader.GetGlobalTexture("_CameraDepthTexture");
            if (depth != null && Shader.GetGlobalTexture("_PlayfulDepthTexture") != depth)
                Shader.SetGlobalTexture("_PlayfulDepthTexture", depth);
            if (Logs < 2 && depth != null)
            {
                Logs++;
                Plugin.Log.LogInfo("OWNVR eye opaque copy " + src.width + "x" + src.height + ", depth texture during eye render: " +
                    (depth != null ? depth.name + " " + depth.width + "x" + depth.height : "none"));
            }
            if (dst != src) Graphics.Blit(src, dst);
        }

        private static RenderTexture CreateGrab(RenderTexture old, int width, int height, RenderTextureFormat format, string name)
        {
            if (old != null) { old.Release(); Destroy(old); }
            var rt = new RenderTexture(width, height, 0, format);
            rt.name = name;
            rt.filterMode = FilterMode.Bilinear;
            rt.wrapMode = TextureWrapMode.Clamp;
            rt.useMipMap = false;
            rt.autoGenerateMips = false;
            return rt;
        }

        private void OnDisable()
        {
            // Free GPU memory while the eye is disabled. Release() only: the objects
            // stay valid and Unity re-creates them on the next Blit, so re-enabling
            // needs no allocation and the size/format reuse check above still applies.
            if (_grab != null) _grab.Release();
            if (_small != null) _small.Release();
        }

        private void OnDestroy()
        {
            if (_grab != null) { _grab.Release(); Destroy(_grab); _grab = null; }
            if (_small != null) { _small.Release(); Destroy(_small); _small = null; }
        }
    }
}
