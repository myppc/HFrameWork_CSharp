using UnityEngine;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace UnityToolkit
{
    public interface IUIUpdate { void OnUpdate(); }
    public interface IUIEscHandler { void OnEsc(); }
    public abstract class UIComponent
    {
        public virtual void OnDisplay() {}
        public virtual void OnShow() {}
        public virtual void OnHide() {}
        public virtual void OnActive() {}
        public virtual void OnDeActive() {}
        public virtual void OnDestroy() {}
    }

    public abstract class BaseUI
    {
        public GameObject gameObject {get;internal set;}
        public UIID uiid {get;internal set;}
        public UIMgr Manager {get;internal set;}
        public bool isOpen {get;internal set;}
        public bool blockEscClose;
        bool visible, focused;
        int version;
        object result;
        TaskCompletionSource<object> close;
        readonly Dictionary<Type,UIComponent> components=new();

        public Canvas GetCanvas()=>gameObject.GetComponentInParent<Canvas>();
        public bool IsActive()=>focused;
        public bool IsVisible()=>visible;
        public void AddSubComponent<T>(T component) where T:UIComponent => components.Add(typeof(T),component);
        public T GetSubComponent<T>() where T:UIComponent => components.TryGetValue(typeof(T),out var c)?c as T:null;
        public void CloseUIForms()=>Manager.CloseUI(uiid);
        public void SetCloseResult(object value)=>result=value;
        public Task<object> AwaitCloseWithResult()=>close?.Task??Task.FromResult(result);
        public Task AwaitClose()=>AwaitCloseWithResult();

        internal void BeginOpen()
        {
            isOpen=true;version++;
            result=null;
            close=new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        internal void EndOpen()
        {
            isOpen=false;version++;
            close?.TrySetResult(result);
        }
        internal void Display(object param)
        {
            int stamp=version;
            OnDisplay(param);
            ForComponents(stamp,c=>c.OnDisplay());
        }
        internal void Focus(bool value)
        {
            if(focused==value)return;
            int stamp=version;
            focused=value;
            if(value)OnActive();else OnDeActive();
            ForComponents(stamp,value ? c=>c.OnActive() : c=>c.OnDeActive());
        }
        internal void Visible(bool value)
        {
            if(value==visible)return;
            int stamp=version;
            visible=value;
            if(value)
            {
                gameObject.SetActive(true);
                if(version!=stamp||!visible)return;
                OnShow();
                ForComponents(stamp,c=>c.OnShow());
            }
            else
            {
                gameObject.SetActive(false);
                OnHide();
                ForComponents(stamp,c=>c.OnHide());
            }
        }
        void ForComponents(int stamp, Action<UIComponent> invoke)
        {
            if(stamp!=version||components.Count==0)return;
            foreach(var c in new List<UIComponent>(components.Values))
            {
                if(stamp!=version)return;
                invoke(c);
            }
        }
        internal void Release()
        {
            ForComponents(version,c=>c.OnDestroy());
            components.Clear();
            OnDestroy();
        }

        public virtual void OnCreate(){}
        public virtual void OnDisplay(object param=null){}
        public virtual void OnShow(){}
        public virtual void OnHide(){}
        public virtual void OnActive(){}
        public virtual void OnDeActive(){}
        public virtual void OnDestroy(){}
    }
}