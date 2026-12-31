using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityToolkit
{
    public enum ESceneEvent
    {
        ON_SCENE_CHANGE_START, ON_SCENE_RES_PRE_LOADED, ON_SCENE_PRE_LOADED,
        ON_SCENE_LOADED, ON_SCENE_CHANGE_COMPLETE
    }

    public abstract class SceneComponentBase
    {
        public string SceneName {get;internal set;}
        public Scene Scene {get;internal set;}
        public virtual void OnInit(object args){}
        public virtual Task OnLoad()=>Task.CompletedTask;
        public virtual void OnUnLoad(SceneComponentBase next){}
        public virtual void OnComplete(){}
    }

    public interface ISceneProvider
    {
        Task<Scene> LoadAsync(string pathOrName,Action<float> progress);
        Task UnloadAsync(Scene scene);
    }

    public sealed class BuiltinSceneProvider : ISceneProvider
    {
        public async Task<Scene> LoadAsync(string pathOrName,Action<float> progress)
        {
            if(!Application.CanStreamedLevelBeLoaded(pathOrName))
                throw new ArgumentException("场景不在构建列表中 "+pathOrName);
            int before=SceneManager.sceneCount;
            var operation=SceneManager.LoadSceneAsync(pathOrName,LoadSceneMode.Additive);
            if(operation==null)throw new InvalidOperationException("无法加载场景 "+pathOrName);
            while(!operation.isDone)
            {
                progress?.Invoke(operation.progress);
                await Task.Yield();
            }
            var result=SceneManager.GetSceneByPath(pathOrName);
            if(!result.IsValid())result=SceneManager.GetSceneByName(pathOrName);
            if(!result.IsValid()&&SceneManager.sceneCount==before+1)
                result=SceneManager.GetSceneAt(before);
            return result;
        }
        public async Task UnloadAsync(Scene scene)
        {
            if(!scene.IsValid()||!scene.isLoaded)return;
            var op=SceneManager.UnloadSceneAsync(scene);
            if(op==null)throw new InvalidOperationException("无法释放场景 "+scene.name);
            await op;
        }
    }

    /// <summary>采用叠加加载，目标初始化成功才卸载原场景。宿主和加载页应常驻。</summary>
    public sealed class SceneMgr
    {
        readonly ISceneProvider provider;
        SceneComponentBase current,pending;
        Scene scene;
        public bool IsReplacing {get;private set;}
        public Action BeforeSwitch;
        public Action<bool> Loading;
        public Action<float> Progress;
        public event Action<ESceneEvent> Changed;
        public string CurSceneName()=>pending?.SceneName??current?.SceneName??scene.name;
        public T CurScene<T>() where T:SceneComponentBase=>(pending??current) as T;
        public Scene ActiveScene=>scene;
        public SceneMgr(ISceneProvider provider=null)
        {
            this.provider=provider??new BuiltinSceneProvider();
            scene=SceneManager.GetActiveScene();
        }

        static void Report(Action<float> fn,float value)
        {
            try{fn?.Invoke(value);}catch(Exception e){Debug.LogException(e);}
        }
        void Notify(ESceneEvent e,Action<ESceneEvent> call)
        {
            Changed?.Invoke(e);
            call?.Invoke(e);
        }
        public Task EnterScene<T>(string sceneName,Action<ESceneEvent> sceneEvent=null,
            Func<Task> beforeClose=null,object args=null,string address=null) where T:SceneComponentBase,new()
            =>EnterScene(new T(),sceneName,sceneEvent,beforeClose,args,address);

        public async Task EnterScene(SceneComponentBase next,string sceneName,
            Action<ESceneEvent> sceneEvent=null,Func<Task> beforeClose=null,object args=null,string address=null)
        {
            if(IsReplacing)throw new InvalidOperationException("前一次切换尚未完成");
            if(next==null||string.IsNullOrWhiteSpace(sceneName))throw new ArgumentException("场景参数为空");
            string path=string.IsNullOrWhiteSpace(address)?sceneName:address;
            if(scene.isLoaded && (path==scene.path||path==scene.name))
                throw new InvalidOperationException("目标已经是当前场景");
            IsReplacing=true;
            next.SceneName=sceneName;
            pending=next;
            var old=scene;
            Scene staged=default;
            bool committed=false,shown=false;
            try
            {
                BeforeSwitch?.Invoke();
                shown=true;
                Loading?.Invoke(true);
                Report(Progress,0);
                Notify(ESceneEvent.ON_SCENE_CHANGE_START,sceneEvent);
                next.OnInit(args);
                Notify(ESceneEvent.ON_SCENE_RES_PRE_LOADED,sceneEvent);
                staged=await provider.LoadAsync(path,p=>Report(Progress,.8f*Mathf.Clamp01(p)));
                if(!staged.IsValid()||!staged.isLoaded||staged==old)
                    throw new InvalidOperationException("加载后端未返回有效的新场景 "+path);
                next.Scene=staged;
                if(!SceneManager.SetActiveScene(staged))throw new InvalidOperationException("激活新场景失败");
                Report(Progress,.85f);
                Notify(ESceneEvent.ON_SCENE_PRE_LOADED,sceneEvent);
                await next.OnLoad();
                Report(Progress,.95f);
                if(beforeClose!=null)await beforeClose();
                current?.OnUnLoad(next);
                current=next;
                scene=staged;
                pending=null;
                committed=true;
                if(old.IsValid()&&old.isLoaded)await provider.UnloadAsync(old);
                Report(Progress,1);
                shown=false;
                Loading?.Invoke(false);
                Notify(ESceneEvent.ON_SCENE_LOADED,sceneEvent);
                next.OnComplete();
                Notify(ESceneEvent.ON_SCENE_CHANGE_COMPLETE,sceneEvent);
            }
            catch
            {
                if(!committed)
                {
                    pending=null;
                    if(old.IsValid()&&old.isLoaded)SceneManager.SetActiveScene(old);
                    try{next.OnUnLoad(current);}catch(Exception e){Debug.LogException(e);}
                    if(staged.IsValid()&&staged.isLoaded&&staged!=old)await provider.UnloadAsync(staged);
                }
                throw;
            }
            finally
            {
                pending=null;
                try{if(shown)Loading?.Invoke(false);}
                finally{IsReplacing=false;}
            }
        }
    }
}
