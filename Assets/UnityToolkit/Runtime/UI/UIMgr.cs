using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace UnityToolkit
{
    /// <summary>一个实例只管理传入 Canvas 中的一个专用子树。暂停策略由宿主接管。</summary>
    public sealed class UIMgr : MonoBehaviour
    {
        sealed class Entry
        {
            public WindowRule rule;
            public Func<BaseUI> factory;
            public BaseUI view;
            public GameObject shade;
            public int layer;
            public long order;
            public bool closing, creating;
            public int generation;
            public bool shown;
        }

        readonly Dictionary<UIID,Entry> entries=new();
        readonly List<Entry> stack=new(), updateList=new(), orderList=new();
        RectTransform root;
        ResLoader loader;
        bool ownsLoader, sorting, dirty, paused, disposing;
        long serial;
        public event Action<bool> PauseChanged;
        public event Action<UIID> Opened, Closed;
        public bool UseLegacyEscape=true;
        public bool Paused=>paused;

        public void Initialize(Canvas canvas, UIConfig config=null, ResLoader resources=null)
        {
            if(root)throw new InvalidOperationException("UIMgr 已初始化");
            if(!canvas)throw new ArgumentNullException(nameof(canvas));
            root=Stretch("Windows",canvas.transform);
            loader=resources??new ResLoader();
            ownsLoader=resources==null;
            if(config)foreach(var rule in config.windows)Register(rule);
        }

        static RectTransform Stretch(string name,Transform parent)
        {
            var rt=new GameObject(name,typeof(RectTransform)).GetComponent<RectTransform>();
            rt.SetParent(parent,false);
            rt.anchorMin=Vector2.zero;rt.anchorMax=Vector2.one;rt.offsetMin=rt.offsetMax=Vector2.zero;
            return rt;
        }

        public void Register<T>(WindowRule rule) where T:BaseUI,new()=>Register(rule,()=>new T());
        public void Register(WindowRule rule, Func<BaseUI> factory=null)
        {
            if(rule==null||string.IsNullOrWhiteSpace(rule.id))throw new ArgumentException("界面 ID 为空");
            if(entries.ContainsKey(rule.id))throw new ArgumentException("重复界面 "+rule.id);
            if(factory==null)
            {
                var name=string.IsNullOrEmpty(rule.controller)?rule.id:rule.controller;
                Type type=null;
                foreach(var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var t=a.GetType(name,false);
                    if(t==null)continue;
                    if(type!=null && type!=t)throw new ArgumentException("多个程序集含同名控制器 "+name);
                    type=t;
                }
                if(type==null||type.IsAbstract||!typeof(BaseUI).IsAssignableFrom(type)||type.GetConstructor(Type.EmptyTypes)==null)
                    throw new ArgumentException("未找到可创建的 BaseUI 控制器 "+name);
                factory=()=>(BaseUI)Activator.CreateInstance(type);
            }
            entries.Add(rule.id,new Entry{rule=rule,factory=factory});
        }

        public BaseUI GetUI(UIID id)=>entries.TryGetValue(id,out var e)?e.view:null;
        public T GetUI<T>(UIID id) where T:BaseUI=>GetUI(id) as T;
        public bool IsShow(UIID id)=>GetUI(id)?.isOpen==true;
        public BaseUI PreloadUI(UIID id)
        {
            if(!root||disposing)throw new InvalidOperationException("请先初始化 UIMgr");
            if(!entries.TryGetValue(id,out var e))throw new KeyNotFoundException("未注册的 UI "+id);
            if(e.creating||e.closing)throw new InvalidOperationException("窗口正处于创建或关闭回调 "+id);
            if(e.view!=null)return e.view;
            e.creating=true;
            try { return Create(e,id); }
            finally { e.creating=false; }
        }

        BaseUI Create(Entry e, UIID id)
        {
            var v=e.factory()??throw new InvalidOperationException("窗口工厂返回空实例 "+id);
            var prefab=e.rule.prefab;
            if(!prefab&&!string.IsNullOrEmpty(e.rule.resourcePath))
            {
                prefab=loader.LoadAssetSync<GameObject>(new ResourceRequest(e.rule.resourcePath));
                if(!prefab)throw new InvalidOperationException("窗口资源加载失败 "+id);
            }
            var go=prefab?Instantiate(prefab,root,false):Stretch(id.Value,root).gameObject;
            go.SetActive(false);
            go.name=id.Value;
            v.Manager=this;v.uiid=id;v.gameObject=go;
            e.view=v;
            try{v.OnCreate();}
            catch{e.view=null;Destroy(go);throw;}
            return v;
        }

        readonly HashSet<UIID> displaying=new();
        public BaseUI OpenUI(UIID id,object param=null)
        {
            if(displaying.Contains(id))throw new InvalidOperationException("OnDisplay 重复打开同一窗口 "+id);
            var v=PreloadUI(id);
            var e=entries[id];
            int generation=++e.generation;
            if(!v.isOpen)
            {
                v.BeginOpen();
                stack.Add(e);
            }
            e.order=++serial;
            try
            {
                Arrange();
                if(v.isOpen&&e.generation==generation)
                {
                    displaying.Add(id);
                    try
                    {
                        v.Display(param);
                        if(v.isOpen&&e.generation==generation)Opened?.Invoke(id);
                    }
                    finally{displaying.Remove(id);}
                }
                return v;
            }
            catch{if(e.generation==generation)CloseUI(id);throw;}
        }

        public void CloseUI(UIID id)
        {
            if(!entries.TryGetValue(id,out var e)||e.view==null||!e.view.isOpen||e.closing)return;
            var v=e.view;
            e.closing=true;
            e.generation++;
            stack.Remove(e);
            v.EndOpen();
            if(e.shade)e.shade.SetActive(false);
            try{try{v.Focus(false);}finally{v.Visible(false);}}
            finally
            {
                try{if(e.rule.autoDestroy||disposing)Release(e);}
                finally{e.closing=false;Arrange();Closed?.Invoke(id);}
            }
        }

        public void ReleasePreloadedUI(UIID id)
        {
            if(entries.TryGetValue(id,out var e)&&e.view!=null&&!e.view.isOpen&&!e.closing&&!e.creating)
            {
                e.closing=true;
                try{Release(e);}finally{e.closing=false;}
            }
        }
        void Release(Entry e)
        {
            var v=e.view;e.view=null;
            try{v.Release();}
            finally
            {
                if(v.gameObject)Destroy(v.gameObject);
                if(e.shade)Destroy(e.shade);
                e.shade=null;
            }
        }

        public void CloseAllUI()
        {
            var open=stack.ToArray();
            for(int i=open.Length-1;i>=0;i--)CloseUI(open[i].rule.id);
        }
        public bool CloseEscTop()
        {
            for(int i=stack.Count-1;i>=0;i--)
            {
                var e=stack[i];
                if(!e.view.IsVisible())continue;
                if(e.view.blockEscClose)return false;
                if(e.rule.canEsc)
                {
                    if(e.view is IUIEscHandler h)h.OnEsc();else CloseUI(e.rule.id);
                    return true;
                }
                if(e.rule.blockBelow||e.rule.focus)return false;
            }
            return false;
        }

        int Layer(Entry e,int depth=0)
        {
            if(depth>entries.Count)throw new InvalidOperationException("界面层级循环依赖 "+e.rule.id);
            string relative=e.rule.relativeTo;
            if(string.IsNullOrEmpty(relative))return e.rule.layer;
            if(!entries.TryGetValue(relative,out var parent))throw new KeyNotFoundException("相对层不存在 "+relative);
            return Layer(parent,depth+1)+e.rule.relativeOffset;
        }
        static int Compare(Entry a,Entry b)=>a.layer!=b.layer?a.layer.CompareTo(b.layer):a.order.CompareTo(b.order);
        void Arrange()
        {
            if(disposing)return;
            if(sorting){dirty=true;return;}
            sorting=true;
            try
            {
                int iterations=0;
                do
                {
                    if(++iterations>64)throw new InvalidOperationException("窗口回调反复打开和关闭");
                    dirty=false;
                    foreach(var e in stack)e.layer=Layer(e);
                    stack.Sort(Compare);
                    orderList.Clear();orderList.AddRange(stack);
                    Entry focus=null;
                    bool hide=false, pause=false;
                    for(int i=orderList.Count-1;i>=0;i--)
                    {
                        var e=orderList[i];e.shown=!hide;
                        if(!hide)
                        {
                            if(e.rule.focus&&focus==null)focus=e;
                            pause|=e.rule.pause;
                            hide|=e.rule.hideBelow;
                        }
                    }
                    foreach(var e in orderList)
                    {
                        if(e!=focus)e.view.Focus(false);
                        if(dirty)break;
                        if(e.shown&&(e.rule.blockBelow||e.rule.closeOnOutside))
                        {
                            if(!e.shade)
                            {
                                e.shade=Stretch("Mask "+e.rule.id,root).gameObject;
                                e.shade.AddComponent<Image>().color=new Color(0,0,0,e.rule.maskAlpha);
                                if(e.rule.closeOnOutside)e.shade.AddComponent<Button>().onClick.AddListener(()=>CloseUI(e.rule.id));
                            }
                            e.shade.SetActive(true);e.shade.transform.SetAsLastSibling();
                        }
                        else if(e.shade)e.shade.SetActive(false);
                        if(e.shown)e.view.gameObject.transform.SetAsLastSibling();
                        e.view.Visible(e.shown);
                        if(dirty)break;
                    }
                    if(dirty)continue;
                    focus?.view?.Focus(true);
                    if(!dirty&&paused!=pause){paused=pause;PauseChanged?.Invoke(paused);}
                }while(dirty);
            }
            finally{orderList.Clear();sorting=false;}
        }

        void Update()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            if(UseLegacyEscape&&Input.GetKeyDown(KeyCode.Escape))CloseEscTop();
#endif
            updateList.Clear();updateList.AddRange(stack);
            foreach(var e in updateList)
                if(e.view is IUIUpdate tick && e.view.isOpen && e.view.IsVisible())tick.OnUpdate();
            updateList.Clear();
        }
        void OnDestroy()
        {
            disposing=true;
            foreach(var e in entries.Values)
            {
                if(e.view==null)continue;
                e.view.EndOpen();
                try{Release(e);}catch(Exception ex){Debug.LogException(ex);}
            }
            if(root)Destroy(root.gameObject);
            if(ownsLoader)loader?.Dispose();
            if(paused)PauseChanged?.Invoke(false);
        }
    }
}