using System.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Utils;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Carowinds.Passdown.Desktop.Controls;

/// <summary>
/// Phase 43A (owner-reported defect): the Placement name field — an <see cref="AutoCompleteBox"/> whose picked suggestion
/// stays the field's text. Looks and behaves exactly like the suggestion box it replaces (same style key, template and
/// styles); presentation only.
/// <para>
/// Why: a suggestion picked with the mouse closes the list on the press, so the box's list keeps that person selected
/// while the box still remembers the text typed to find them. When the field's suggestions are later replaced (every return
/// to Placement, a roster change), the list loses its selection, and the box answers a list that "un-chose" its item by
/// putting the remembered typed text back into the field — which then reached the placement through the two-way binding.
/// A list behind a closed drop-down is never a person's choice, so that one event is not passed on. Everything the user
/// does with the list open — picking, arrowing back to what was typed, Escape — is unchanged, and typing, replacing and
/// clearing the field go through the text box as before.
/// </para>
/// </summary>
public sealed class PlacementNameBox : AutoCompleteBox
{
    protected override Type StyleKeyOverride => typeof(AutoCompleteBox);

    protected override ISelectionAdapter? GetSelectionAdapterPart(INameScope nameScope) =>
        base.GetSelectionAdapterPart(nameScope) is { } adapter ? new ClosedListGuard(this, adapter) : null;

    /// <summary>Passes everything to the box's own adapter, except the list losing its selection while the drop-down is closed.</summary>
    internal sealed class ClosedListGuard : ISelectionAdapter
    {
        private readonly AutoCompleteBox _box;
        private readonly ISelectionAdapter _inner;

        public ClosedListGuard(AutoCompleteBox box, ISelectionAdapter inner)
        {
            _box = box;
            _inner = inner;
            _inner.SelectionChanged += OnInnerSelectionChanged;
        }

        public event EventHandler<SelectionChangedEventArgs>? SelectionChanged;

        public event EventHandler<RoutedEventArgs>? Commit
        {
            add => _inner.Commit += value;
            remove => _inner.Commit -= value;
        }

        public event EventHandler<RoutedEventArgs>? Cancel
        {
            add => _inner.Cancel += value;
            remove => _inner.Cancel -= value;
        }

        public object? SelectedItem
        {
            get => _inner.SelectedItem;
            set => _inner.SelectedItem = value;
        }

        public IEnumerable? ItemsSource
        {
            get => _inner.ItemsSource;
            set => _inner.ItemsSource = value;
        }

        public void HandleKeyDown(KeyEventArgs e) => _inner.HandleKeyDown(e);

        /// <summary>True when the event would only clear the box's choice while its list is not shown.</summary>
        internal static bool IsStaleClear(bool isDropDownOpen, SelectionChangedEventArgs e) =>
            !isDropDownOpen && e.AddedItems.Count == 0;

        private void OnInnerSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (!IsStaleClear(_box.IsDropDownOpen, e))
            {
                SelectionChanged?.Invoke(sender, e);
            }
        }
    }
}
