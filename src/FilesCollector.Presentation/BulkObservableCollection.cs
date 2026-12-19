using System.Collections.Specialized;
using System.ComponentModel;

namespace FilesCollector.Presentation;

/// <summary>
/// An observable collection whose content can be replaced at once with a single
/// <see cref="NotifyCollectionChangedAction.Reset"/>: a list of 100 000 search results is
/// shown in one update instead of 100 000. A list control keeps the selected items that are
/// still in the collection after a reset.
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        CheckReentrancy();
        Items.Clear();
        if (Items is List<T> list)
        {
            list.AddRange(items);
        }
        else
        {
            foreach (var item in items)
            {
                Items.Add(item);
            }
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
