using UnityEngine;
using UnityEngine.EventSystems;

namespace UnityToolkit
{
    /// <summary>Hover timing uses unscaled time, including when the host game is paused.</summary>
    [DisallowMultipleComponent]
    public sealed class TipTrigger : MonoBehaviour, IPointerEnterHandler, IPointerMoveHandler,
        IPointerExitHandler, IPointerDownHandler, IScrollHandler
    {
        public TipPresenter presenter;
        public TipContent content = new TipContent();
        [Min(0)] public float delay = .35f;
        [Min(0)] public float movementTolerance = 10f;
        bool waiting;
        float due;
        Vector2 start, current;
        int pointerId;

        public void Bind(TipPresenter target, TipContent data)
        {
            Cancel();
            presenter = target;
            content = data;
        }

        public void OnPointerEnter(PointerEventData e)
        {
            if (!presenter || !presenter.isActiveAndEnabled) return;
            pointerId = e.pointerId;
            current = start = e.position;
            waiting = true;
            due = Time.unscaledTime + delay;
        }

        public void OnPointerMove(PointerEventData e)
        {
            if (e.pointerId != pointerId || !presenter) return;
            current = e.position;
            if (waiting && (current - start).sqrMagnitude > movementTolerance * movementTolerance)
            {
                due = Time.unscaledTime + delay;
                start = current;
            }
            else if (presenter.Owns(this)) presenter.Follow(current);
        }

        void Update()
        {
            if (!waiting || Time.unscaledTime < due) return;
            waiting = false;
            if (presenter && presenter.isActiveAndEnabled) presenter.ShowFor(this, content, current);
        }

        public void OnScroll(PointerEventData e)
        {
            if (presenter && presenter.Owns(this) && presenter.ScrollLimit > 0)
            {
#if ENABLE_LEGACY_INPUT_MANAGER
                if (presenter.useLegacyShortcuts) return;
#endif
                presenter.ScrollBy(-e.scrollDelta.y * 48f);
                return;
            }
            if (transform.parent) ExecuteEvents.ExecuteHierarchy(transform.parent.gameObject, e, ExecuteEvents.scrollHandler);
        }

        public void OnPointerDown(PointerEventData e) => Cancel();
        public void OnPointerExit(PointerEventData e)
        {
            if (pointerId == e.pointerId) Cancel();
        }

        void OnDisable() => Cancel();

        void Cancel()
        {
            waiting = false;
            if (presenter && presenter.Owns(this)) presenter.Hide();
        }
    }
}
