using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.U2D;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityToolkit
{
    /// <summary>一个后端实例由一个加载器持有。异步方法在主线程调用。</summary>
    public interface IResourceProvider
    {
        Object Load(string key, Type type);
        Task<Object> LoadAsync(string key, Type type);
        void Release(string key, Object asset);
    }

    public sealed class ResourcesProvider : IResourceProvider
    {
        public Object Load(string key, Type type) => Resources.Load(key, type);
        public async Task<Object> LoadAsync(string key, Type type)
        {
            var request = Resources.LoadAsync(key, type);
            await request;
            return request.asset;
        }
        // Unity 内置 Resources 资源由引擎管理，释放共享引用后在适当时机调用 ReleaseUnused。
        public void Release(string key, Object asset) { }
    }

    /// <summary>同键请求合并。以加载器为资源生命周期边界，视图全部释放后再 Dispose。</summary>
    public sealed class ResLoader : IDisposable
    {
        readonly IResourceProvider provider;
        readonly Dictionary<(int,ResType), ResourceRequest> mappings = new();
        readonly Dictionary<(string, Type), Object> cache = new();
        readonly Dictionary<(string, Type), Task<Object>> loading = new();
        readonly Dictionary<(string, string), Sprite> sprites = new();
        readonly Dictionary<Image, long> sharedTargets = new();
        long next;
        bool disposed;

        public ResLoader(IResourceProvider provider = null, ResourceMapping mapping = null)
        {
            this.provider = provider ?? new ResourcesProvider();
            if (mapping) mapping.ApplyTo(this);
        }

        public static void Validate(ResourceRequest r)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            if (string.IsNullOrWhiteSpace(r.AtlasPath))
            {
                if (string.IsNullOrWhiteSpace(r.DirectAssetPath)) throw new ArgumentException("资源路径不能为空");
            }
            else if (string.IsNullOrWhiteSpace(r.AssetName)) throw new ArgumentException("请填写图集中的图片名");
        }

        static ResourceRequest Copy(ResourceRequest r) => new ResourceRequest(r.DirectAssetPath,r.ResourceType)
            {AtlasPath=r.AtlasPath, AssetName=r.AssetName};

        public void Register(int id, ResourceRequest request)
        {
            Guard();
            Validate(request);
            mappings[(id,request.ResourceType)]=Copy(request);
        }

        public ResourceRequest GenerateRequest(int id, ResType type)
        {
            Guard();
            return mappings.TryGetValue((id,type),out var r) ? Copy(r) : null;
        }

        void Guard()
        {
            if (disposed) throw new ObjectDisposedException(nameof(ResLoader));
        }

        static T Missing<T>(string key,bool quiet) where T:Object
        {
            if (!quiet) Debug.LogWarning($"[ResLoader] 找不到 {typeof(T).Name} 资源 {key}");
            return null;
        }

        static (string key,Type type) Key<T>(ResourceRequest r) where T:Object
        {
            Validate(r);
            if (string.IsNullOrWhiteSpace(r.AtlasPath)) return (r.DirectAssetPath,typeof(T));
            if(typeof(T)!=typeof(Sprite)) throw new ArgumentException("图集子图需使用 Sprite");
            return (r.AtlasPath,typeof(SpriteAtlas));
        }

        T Resolve<T>(ResourceRequest r, Object asset, bool quiet) where T:Object
        {
            Guard();
            if (!string.IsNullOrWhiteSpace(r.AtlasPath))
            {
                var key=(r.AtlasPath,r.AssetName);
                if (!sprites.TryGetValue(key,out var sprite) || !sprite)
                {
                    sprite = (asset as SpriteAtlas)?.GetSprite(r.AssetName);
                    if(sprite) sprites[key]=sprite;
                }
                return sprite ? (T)(Object)sprite : Missing<T>(r.AtlasPath+"/"+r.AssetName,quiet);
            }
            return asset && asset is T obj ? obj : Missing<T>(r.DirectAssetPath,quiet);
        }

        public T LoadAssetSync<T>(int id, ResType type, bool quiet=false) where T:Object
        {
            var r=GenerateRequest(id,type);
            return r==null ? Missing<T>($"{id}/{type}",quiet) : LoadAssetSync<T>(r, quiet);
        }

        public T LoadAssetSync<T>(ResourceRequest r,bool quiet=false) where T:Object
        {
            Guard();
            var key=Key<T>(r);
            if (!cache.TryGetValue(key,out var obj) || !obj)
            {
                if (loading.ContainsKey(key)) throw new InvalidOperationException("该资源正在异步加载，请等待同键请求完成");
                obj=provider.Load(key.key,key.type);
                if (obj) cache[key]=obj;
            }
            return Resolve<T>(r,obj,quiet);
        }

        public Task<T> LoadAssetAsync<T>(int id,ResType type,bool quiet=false,CancellationToken token=default) where T:Object
        {
            var r=GenerateRequest(id,type);
            return r==null ? Task.FromResult(Missing<T>($"{id}/{type}",quiet)) : LoadAssetAsync<T>(r,quiet,token);
        }

        public async Task<T> LoadAssetAsync<T>(ResourceRequest request,bool quiet=false,CancellationToken token=default) where T:Object
        {
            Guard();
            token.ThrowIfCancellationRequested();
            var key=Key<T>(request);
            var r=Copy(request);
            if (!cache.TryGetValue(key,out var obj)|| !obj)
            {
                if (!loading.TryGetValue(key,out var task))
                {
                    task=provider.LoadAsync(key.key,key.type);
                    loading.Add(key,task);
                }
                try
                {
                    obj=await task;
                    if (loading.TryGetValue(key,out var owner) && ReferenceEquals(owner,task) && loading.Remove(key) && obj)
                    {
                        if (disposed) provider.Release(key.key,obj);
                        else cache[key]=obj;
                    }
                }
                catch
                {
                    if (loading.TryGetValue(key, out var active) && active==task) loading.Remove(key);
                    throw;
                }
            }
            token.ThrowIfCancellationRequested();
            return Resolve<T>(r,obj,quiet);
        }

        public Task SetSpriteAsync(Image image,int id,ResType type,Action onFinis=null,CancellationToken token=default)
            => SetSpriteAsync(image,GenerateRequest(id,type),onFinis,token);

        public void CancelSprite(Image image)
        {
            if (!ReferenceEquals(image,null)) sharedTargets.Remove(image);
        }

        public async Task SetSpriteAsync(Image image,ResourceRequest request,Action onFinis=null,CancellationToken token=default)
        {
            Guard();
            if (!image) return;
            var serial=++next;
            sharedTargets[image]=serial;
            try
            {
                if(request==null) return;
                var sprite=await LoadAssetAsync<Sprite>(request, false,token);
                if (!image || !image.isActiveAndEnabled || !sharedTargets.TryGetValue(image,out var current) || current!=serial) return;
                image.sprite=sprite;
                onFinis?.Invoke();
            }
            finally
            {
                if(sharedTargets.TryGetValue(image,out var cur)&&cur==serial) sharedTargets.Remove(image);
            }
        }

        public void ReleaseUnused() => Resources.UnloadUnusedAssets();
        public void Dispose()
        {
            if(disposed) return;
            disposed=true;
            sharedTargets.Clear();
            foreach(var sprite in sprites.Values) if(sprite)
            {
                if(Application.isPlaying) Object.Destroy(sprite); else Object.DestroyImmediate(sprite);
            }
            sprites.Clear();
            foreach(var kv in cache) provider.Release(kv.Key.Item1,kv.Value);
            cache.Clear();
            mappings.Clear();
            // 在途任务完成后由首个等待者释放一次。
        }
    }
}
