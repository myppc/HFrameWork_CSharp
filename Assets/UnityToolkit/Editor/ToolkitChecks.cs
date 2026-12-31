using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace UnityToolkit.Editor
{
    public static class ToolkitChecks
    {
        const string Home="Assets/UnityToolkit/Samples/Scenes/ToolkitHome.unity";
        const string Lab="Assets/UnityToolkit/Samples/Scenes/ToolkitLab.unity";

        [MenuItem("Tools/UnityToolkit/打开演示场景",false,1)]
        public static void OpenDemo()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)return;
            if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
            if(!File.Exists(Home))throw new FileNotFoundException(Home);
            EditorSceneManager.OpenScene(Home);
        }

        [MenuItem("Tools/UnityToolkit/将两个示例场景加入构建列表",false,2)]
        public static void AddDemoScenes()
        {
            var list=EditorBuildSettings.scenes.ToList();
            foreach(string file in new[]{Home,Lab})
            {
                if(!File.Exists(file))throw new FileNotFoundException(file);
                int i=list.FindIndex(s=>s.path==file);
                var entry=new EditorBuildSettingsScene(file,true);
                if(i>=0)list[i]=entry;else list.Add(entry);
            }
            EditorBuildSettings.scenes=list.ToArray();
        }

        sealed class Step:IStaggerSequenceTask
        {
            public int remains=2;
            public bool ExecuteStep(bool first)
            {
                Assert(first==(remains==2),"Step.first");
                return --remains==0;
            }
            public bool FinishPendingSteps(){remains=0;return true;}
            public void Execute()=>FinishPendingSteps();
        }
        sealed class Pipe:IStaggerPipelineTask
        {
            public int StageCount=>2;
            public int stage;
            public void Execute(int n){Assert(n==stage,"pipeline order");stage++;}
        }
        static void Assert(bool ok,string name)
        {
            if(!ok)throw new InvalidOperationException("Toolkit self-check failed: "+name);
        }

        [MenuItem("Tools/UnityToolkit/Checks/全套自检",false,10)]
        public static void Run()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("请在编辑模式执行");
            EventTimerChecks.Run();
            PoolScrollChecks.Run();
            LoggingChecks.Run(Path.GetFullPath("Library/UnityToolkit/Checks"));
            // GameBridge 可单独移除，运行时与主体程序集没有引用关系。
            var bridge = Type.GetType("UnityToolkit.Editor.GameBridgeWindow, UnityToolkit.GameBridge.Editor");
            if (bridge != null) bridge.GetMethod("Check").Invoke(null,null);
            LangueChecks.Run();
            BindingTipsChecks.Run();
            SaveChecks.Run(Path.GetFullPath("Library/UnityToolkit/Checks"));
            int count=0;
            using(var q=new StaggerDispatcher(2,frameStride:2))
            {
                for(int i=0;i<5;i++)q.Enqueue(()=>count++);
                q.Tick(1);q.Tick(2);q.Tick(2);Assert(count==2,"frame budget");
                q.DrainAll();Assert(count==5,"drain");
                var job=new Step();q.Enqueue(job);q.Enqueue(()=>count++);
                q.Tick(4);Assert(job.remains==1&&count==5,"sequence");
                q.Tick(6);Assert(job.remains==0&&count==6,"sequence resume");
                int errors=0;q.OnError=e=>errors++;
                q.Enqueue(()=>throw new InvalidOperationException());q.Enqueue(()=>count++);
                q.Tick(8);Assert(errors==1&&count==7,"failure isolation");
            }
            using(var cancel=new StaggerDispatcher(drainPolicy:StaggerDrainPolicy.Cancel))
            {
                cancel.Enqueue(()=>count++);cancel.DrainAll();
                Assert(cancel.PendingCount==0&&count==7,"cancel");
            }
            using(var p=new StaggerPipeline("test",new[]{1,1},new StaggerDrainPolicy[2]){SeparateFrames=true})
            {
                var job=new Pipe(); p.Enqueue(job);
                p.Tick(0);p.Tick(0);Assert(job.stage==1,"one stage");
                p.Tick(1);Assert(job.stage==2&&p.PendingCount==0,"pipeline");
            }
            if(ToolkitConfigCheck.Check()!=0)throw new InvalidOperationException("Configuration errors");
            Debug.Log("[TOOLKIT] PASS editor: configuration, language, binding, tips, saves, scheduling, events, timer, pool, scrolling, logging");
        }
    }
}
