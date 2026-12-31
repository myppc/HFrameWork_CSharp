using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

namespace UnityToolkit.Samples
{
    // 示例只在 ToolkitHome 场景显式启动，不接管宿主工程的启动流程。
    public sealed class ToolkitDemo : MonoBehaviour
    {
        public const string Home = "ToolkitHome", Lab = "ToolkitLab";
        public UIConfig windows;
        public ResourceMapping mapping;
        public Canvas Canvas {get;private set;}
        public UIMgr UI {get;private set;}
        public ResLoader Loader {get;private set;}
        public SceneMgr Scenes {get;private set;}
        public TipPresenter Tips {get;private set;}
        public bool Ready {get;private set;}
        public int Completed {get;private set;}
        public static ToolkitDemo Current {get;private set;}
        Font font;
        bool customFont;
        Text status, heading, progress, location;
        Image meter;
        StaggerDispatcher tasks;
        Button run,open,save,swap,load,language;
        GameObject loading;
        static readonly Color Ink=ColorOf("12222F"), Panel=ColorOf("1B3346"), Pale=ColorOf("ACC4D4"), Mint=ColorOf("6EE6C2");
        static Color ColorOf(string hex){ColorUtility.TryParseHtmlString("#"+hex,out var c);return c;}
        static RectTransform Box(Transform parent,string name,float x,float y,float w,float h)
        {
            var rt=new GameObject(name,typeof(RectTransform)).GetComponent<RectTransform>();
            rt.SetParent(parent,false);
            rt.anchorMin=rt.anchorMax=rt.pivot=new Vector2(0,1);
            rt.anchoredPosition=new Vector2(x,-y);
            rt.sizeDelta=new Vector2(w,h);
            return rt;
        }
        internal static Image Block(Transform p,string id,float x,float y,float w,float h,Color c)
        {
            var image=Box(p,id,x,y,w,h).gameObject.AddComponent<Image>();
            image.color=c;
            return image;
        }
        internal Text Label(Transform p,string text,float x,float y,float width,float height,int size,Color color,bool bold=false)
        {
            var t=Box(p,"Label",x,y,width,height).gameObject.AddComponent<Text>();
            t.font=font;t.text=text;t.fontSize=size;t.alignment=TextAnchor.MiddleLeft;
            t.fontStyle=bold?FontStyle.Bold:FontStyle.Normal;t.color=color;t.raycastTarget=false;
            t.resizeTextForBestFit=true;t.resizeTextMinSize=11;t.resizeTextMaxSize=size;
            return t;
        }
        internal Button ButtonAt(Transform p,string id,float x,float y,float width,int key,Action action,bool accent=false)
        {
            var img=Block(p,id,x,y,width,48,accent?Mint:ColorOf("2B4D63"));
            var btn=img.gameObject.AddComponent<Button>();btn.targetGraphic=img;
            btn.onClick.AddListener(()=>action());
            var txt=Label(img.transform,"",8,0,width-16,48,17,accent?Ink:Color.white,true);
            txt.alignment=TextAnchor.MiddleCenter;
            txt.gameObject.AddComponent<LangueSetter>().Bind(key);
            return btn;
        }
        void Awake()
        {
            if(Current&&Current!=this){Destroy(gameObject);return;}
            Current=this;
            DontDestroyOnLoad(gameObject);
            var canvasObject=new GameObject("Toolkit Demo",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler),typeof(GraphicRaycaster));
            canvasObject.transform.SetParent(transform,false);
            Canvas=canvasObject.GetComponent<Canvas>();Canvas.renderMode=RenderMode.ScreenSpaceOverlay;
            var scaler=canvasObject.GetComponent<CanvasScaler>();scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution=new Vector2(1280,720);scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;
            if(!FindFirstObjectByType<EventSystem>())
            {
                var ev=new GameObject("EventSystem",typeof(EventSystem));
                ev.transform.SetParent(transform,false);
#if ENABLE_LEGACY_INPUT_MANAGER
                ev.AddComponent<StandaloneInputModule>();
#else
                var input=Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
                if(input!=null)ev.AddComponent(input);
#endif
            }
            font=Font.CreateDynamicFontFromOSFont(new[]{"Microsoft YaHei","PingFang SC","Noto Sans CJK SC","Arial"},20);
            if(!font)font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            else customFont=true;
            WriteTranslations();
            Langue.SetLanguage(font.HasCharacter('工')?LangueTag.Chinese:LangueTag.English);
            Loader=new ResLoader(mapping:mapping);
            var scheduler=gameObject.AddComponent<StaggerDispatcherComponent>();
            tasks=scheduler.Register(new StaggerDispatcher(3,"Toolkit Demo",timeBudgetMs:1));
            Scenes=new SceneMgr();
            Scenes.BeforeSwitch=scheduler.DrainAll;
            UI=gameObject.AddComponent<UIMgr>();
            UI.Initialize(Canvas,windows,Loader);
            Build();
            Langue.Changed+=UpdateLabels;
            UpdateLabels();
            Ready=true;
        }

        void WriteTranslations()
        {
            void Add(int k,string cn,string en,string ru)=>Langue.Register(k,cn,en,ru);
            Add(900101,"组件与窗口","Windows & binding","Окна и привязки");
            Add(900102,"分帧与加载","Frame scheduling","Планировщик");
            Add(900103,"场景与存档","Scenes & saves","Сцены и сохранения");
            Add(900104,"打开测试弹窗","Open dialog","Открыть окно");
            Add(900105,"切换语言","Switch language","Сменить язык");
            Add(900106,"执行 240 个任务","Run 240 tasks","Запустить 240 задач");
            Add(900107,"异步加载文本","Load a text asset","Загрузить текст");
            Add(900108,"切换场景","Switch scene","Сменить сцену");
            Add(900109,"管理存档","Manage saves","Сохранения");
            Add(900110,"关闭并返回","Close and return","Закрыть");
            Add(900111,"悬停查看提示，按住左 Alt 展开详情。","Hover a button. Hold left Alt for details.","Наведите указатель. Удерживайте левый Alt.");
            Add(900112,"欢迎使用 Unity 工具包","Unity Toolkit playground","Тестирование Unity Toolkit");
            Add(900113,"返回时检查焦点、遮罩和窗口复用。","Check focus, masking and reuse when closing.","Проверка фокуса и повторного открытия.");
            Add(900114,"功能演示","Toolkit demo","Демонстрация");
            Add(900115,"就绪","Ready","Готово");
        }
        void Build()
        {
            var rt=Box(Canvas.transform,"Dashboard",0,0,1280,720);
            rt.anchorMin=rt.anchorMax=rt.pivot=Vector2.one*.5f;
            rt.anchoredPosition=Vector2.zero;rt.SetAsFirstSibling();
            rt.gameObject.AddComponent<Image>().color=Ink;
            Block(rt,"Accent",62,62,7,25,Mint);
            Label(rt,"UNITY   /   TOOLKIT     +     01",83,58,540,34,18,Mint,true);
            heading=Label(rt,"",62,105,1060,76,44,Color.white,true);
            Label(rt,"",64,180,1080,42,19,Pale).gameObject.AddComponent<LangueSetter>().Bind(900111);
            location=Label(rt,"",952,56,264,36,17,Pale);
            location.alignment=TextAnchor.MiddleRight;
            var tiles=new RectTransform[3];
            for(int i=0;i<3;i++)
            {
                var tile=Block(rt,"Section "+i,64+i*392,248,368,284,Panel).rectTransform;tiles[i]=tile;
                Label(tile,"0"+(i+1)+"     /     "+new[]{"INTERFACE","PERFORMANCE","WORKFLOW"}[i],24,18,316,32,14,Mint,true);
                Label(tile,"",24,53,320,52,29,Color.white,true).gameObject.AddComponent<LangueSetter>().Bind(900101+i);
            }
            open=ButtonAt(tiles[0],"Open",24,122,320,900104,Open,true);
            language=ButtonAt(tiles[0],"Language",24,186,320,900105,Language);
            run=ButtonAt(tiles[1],"Queue",24,122,320,900106,Schedule);
            load=ButtonAt(tiles[1],"Load",24,186,320,900107,ReadText);
            swap=ButtonAt(tiles[2],"Switch",24,122,320,900108,Travel);
            save=ButtonAt(tiles[2],"Save",24,186,320,900109,()=>SaveSlotsExample.Show(Canvas));
            status=Label(rt,"",64,562,1000,40,18,Pale);
            progress=Label(rt,"",1040,562,176,40,17,Mint,true);
            progress.alignment=TextAnchor.MiddleRight;
            Block(rt,"Track",64,624,1152,5,Panel);
            meter=Block(rt,"Progress",64,624,1152,5,Mint);
            meter.rectTransform.sizeDelta=new Vector2(0,5);
            Label(rt,"UnityToolkit    /    Runtime samples",64,644,850,27,13,Pale);
            Tips=TipPresenter.Create(Canvas);Tips.font=font;
            var cover=Block(Canvas.transform,"Loading",0,0,1280,720,Ink);
            cover.rectTransform.anchorMax=Vector2.one;cover.rectTransform.anchorMin=Vector2.zero;
            cover.rectTransform.offsetMin=cover.rectTransform.offsetMax=Vector2.zero;
            loading=cover.gameObject;
            var loadMsg=Label(cover.transform,"Loading",0,0,540,92,29,Mint,true);
            var lt=loadMsg.rectTransform;lt.anchorMax=lt.anchorMin=lt.pivot=Vector2.one*.5f;lt.anchoredPosition=Vector2.zero;
            loadMsg.alignment=TextAnchor.MiddleCenter;loading.SetActive(false);
            Scenes.Loading=on=>{Tips.Hide();loading.SetActive(on);if(on)loading.transform.SetAsLastSibling();};
            Scenes.Progress=p=>loadMsg.text="Loading   "+Mathf.RoundToInt(p*100)+"%";
            Scenes.Changed+=step=>{if(step==ESceneEvent.ON_SCENE_CHANGE_COMPLETE)UpdateLabels();};
        }
        void UpdateLabels()
        {
            heading.text=900112.ToLangue();
            location.text=Scenes.CurSceneName()+"    /    "+Langue.Current;
            status.text=900115.ToLangue();
            var buttons=new[]{open,language,run,load,swap,save};
            string[] labels={"UIMgr + ComponentGroup","Langue","StaggerDispatcher","ResLoader","SceneMgr","SaveStore"};
            for(int i=0;i<buttons.Length;i++)
            {
                var b=buttons[i];var trigger=b.GetComponent<TipTrigger>()??b.gameObject.AddComponent<TipTrigger>();
                trigger.Bind(Tips,new TipContent().Title((900104+i).ToLangue()).Divider().Text(labels[i])
                    .KeyValue("Scene",Scenes.CurSceneName()).Column().Text(900111.ToLangue(),TipVisibility.Detail));
            }
        }
        public void Language()=>Langue.SetLanguage((LangueTag)(((int)Langue.Current+1)%3));
        public async void Open()
        {
            Tips.Hide();
            var result=await UI.OpenUI("Demo.Dialog",900113.ToLangue()).AwaitCloseWithResult();
            if(this)status.text="UIMgr     /     "+(result??"ESC");
        }
        public void Schedule()
        {
            if(tasks.PendingCount!=0)return;
            Completed=0;run.interactable=false;
            for(int i=0;i<240;i++)tasks.Enqueue(Step);
        }
        void Step()
        {
            using var mark=ProfilerHelper.Sample("UnityToolkit.DemoStep");
            Completed++;
            meter.rectTransform.sizeDelta=new Vector2(1152f*Completed/240f,5);
            progress.text=Completed+"  /  240";
            if(Completed==240)run.interactable=true;
        }
        async void ReadText()
        {
            try
            {
                var text=await Loader.LoadAssetAsync<TextAsset>(101,ResType.Text);
                if(this)status.text=text?text.text:"Missing asset";
            }
            catch(Exception e){Debug.LogException(e);}
        }
        async void Travel()
        {
            if(Scenes.IsReplacing)return;
            var name=Scenes.CurSceneName()==Home?Lab:Home;
            try{await Scenes.EnterScene<SampleScene>(name,address:ScenePath(name));}
            catch(Exception e){status.text=e.Message;Debug.LogException(e);}
        }
        public static string ScenePath(string name)=>"Assets/UnityToolkit/Samples/Scenes/"+name+".unity";
        void OnDestroy()
        {
            if(Current!=this)return;
            Current=null;
            Langue.Changed-=UpdateLabels;
            Loader?.Dispose();
            if(customFont&&font)Destroy(font);
        }
    }

    public sealed class SampleScene:SceneComponentBase {}

    [UnityEngine.Scripting.Preserve]
    public sealed class DemoDialog:BaseUI
    {
        Text body;
        public override void OnCreate()
        {
            var group=gameObject.GetComponent<ComponentGroup>();
            group.GetComp<Button>("closeBtn").onClick.AddListener(()=>{SetCloseResult("OK");CloseUIForms();});
            body=group.GetComp<Text>("bodyText");
            foreach(var t in gameObject.GetComponentsInChildren<Text>(true))t.font=ToolkitDemo.Current.Tips.font;
        }
        public override void OnDisplay(object param=null)=>body.text=param as string??"";
    }
}