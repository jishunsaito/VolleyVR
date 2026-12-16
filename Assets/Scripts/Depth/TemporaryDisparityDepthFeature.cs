using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

/// <summary>Unity 6 URP Render Graph; enqueues a depth export only for a
/// request issued by BackgroundDisparityViewer, never for stimulus cameras.</summary>
public sealed class TemporaryDisparityDepthFeature : ScriptableRendererFeature
{
    [SerializeField] private Shader viewerShader;
    private Material material;
    private DepthPass pass;
    private static Request pending;

    public override void Create()
    {
        CoreUtils.Destroy(material);
        material = viewerShader != null ? CoreUtils.CreateEngineMaterial(viewerShader) : null;
        pass = new DepthPass { renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing };
        pass.ConfigureInput(ScriptableRenderPassInput.Depth);
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        Request request = pending;
        if (request == null || request.enqueued || material == null ||
            request.camera != renderingData.cameraData.camera)
            return;

        request.enqueued = true;
        pass.Setup(request, material);
        renderer.EnqueuePass(pass);
    }

    protected override void Dispose(bool disposing)
    {
        CoreUtils.Destroy(material);
        material = null;
    }

    internal static Request Begin(Camera camera, RenderTexture inverseDepth)
    {
        if (pending != null) throw new InvalidOperationException("Another diagnostic capture is active.");
        var request = new Request { camera = camera, destination = RTHandles.Alloc(inverseDepth) };
        pending = request;
        return request;
    }

    internal sealed class Request : IDisposable
    {
        internal Camera camera;
        internal RTHandle destination;
        internal bool enqueued, executed;
        public void Dispose()
        {
            if (pending == this) pending = null;
            destination?.Release();
            destination = null;
        }
    }

    private sealed class DepthPass : ScriptableRenderPass
    {
        private Request request;
        private Material material;

        internal void Setup(Request current, Material mat)
        {
            request = current;
            material = mat;
        }

        private sealed class PassData
        {
            internal TextureHandle source;
            internal Material material;
            internal Request request;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            if (request == null || material == null) return;
            var resources = frameData.Get<UniversalResourceData>();
            TextureHandle source = resources.cameraDepthTexture;
            if (!source.IsValid()) return;

            TextureHandle destination = graph.ImportTexture(request.destination);
            using (var builder = graph.AddRasterRenderPass<PassData>("Temporary background inverse depth", out var data))
            {
                data.source = source;
                data.material = material;
                data.request = request;
                builder.UseTexture(source, AccessFlags.Read);
                builder.SetRenderAttachment(destination, 0, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
                {
                    Blitter.BlitTexture(ctx.cmd, d.source, new Vector4(1, 1, 0, 0), d.material, 0);
                    d.request.executed = true;
                });
            }
        }
    }
}
