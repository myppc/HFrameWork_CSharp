using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace UnityToolkit
{
    [DisallowMultipleComponent]
    public sealed class LangueSetter : MonoBehaviour
    {
        public long langueId;
        public bool useLangue = true;

        public void Bind(long id)
        {
            langueId = id;
            Refresh();
        }

        void OnEnable()
        {
            Langue.Changed += Refresh;
            Refresh();
        }

        void OnDisable() => Langue.Changed -= Refresh;

        public void Excute() => Refresh(); // Original API spelling.

        public void Refresh()
        {
            if (!this || !useLangue || langueId == 0 || Langue.Count == 0) return;
            Component target = this;
            // Only edit a placeholder, never the live value or the text renderer of an input.
            if (TryGetComponent<InputField>(out var input)) target = input.placeholder;
            else if (TryGetComponent<TMP_InputField>(out var tmpInput)) target = tmpInput.placeholder;
            if (!target) return;
            var legacyParent = target.GetComponentInParent<InputField>(true);
            var tmpParent = target.GetComponentInParent<TMP_InputField>(true);
            var value = langueId.ToLangue();
            if (target.TryGetComponent<Text>(out var text) &&
                (!legacyParent || text != legacyParent.textComponent) && text.text != value)
                text.text = value;
            if (target.TryGetComponent<TMP_Text>(out var tmp) &&
                (!tmpParent || tmp != tmpParent.textComponent) && tmp.text != value)
                tmp.text = value;
        }
    }
}
