using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// Lista observável que avisa em lote: um <c>Add</c> com vários itens, um
/// <c>Remove</c> com vários do começo e um <c>Reset</c> ao trocar tudo. O
/// ItemsRepeater do WinUI aceita mudanças de vários itens; assim 500 registros
/// novos são uma notificação, e não 500.
/// </summary>
public sealed class RangeCollection<T> : IReadOnlyList<T>, IList, INotifyCollectionChanged, INotifyPropertyChanged
{
    private readonly List<T> _items = [];

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Count => _items.Count;

    public T this[int index] => _items[index];

    public void AddRange(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }

        var start = _items.Count;
        _items.AddRange(items);
        Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, items as IList ?? items.ToList(), start));
    }

    /// <summary>Tira os <paramref name="count"/> primeiros (os mais antigos).</summary>
    public void RemoveFirst(int count)
    {
        count = Math.Min(count, _items.Count);
        if (count <= 0)
        {
            return;
        }

        var removed = _items.GetRange(0, count);
        _items.RemoveRange(0, count);
        Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, 0));
    }

    public void ReplaceAll(IEnumerable<T> items)
    {
        _items.Clear();
        _items.AddRange(items);
        Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    public void Clear() => ReplaceAll([]);

    public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

    private void Raise(NotifyCollectionChangedEventArgs args)
    {
        CollectionChanged?.Invoke(this, args);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    // IList só para leitura: o WinUI pede IList para indexar sem copiar.
    object? IList.this[int index]
    {
        get => _items[index];
        set => throw new NotSupportedException();
    }

    bool IList.IsFixedSize => false;

    bool IList.IsReadOnly => true;

    bool ICollection.IsSynchronized => false;

    object ICollection.SyncRoot => this;

    int IList.Add(object? value) => throw new NotSupportedException();

    void IList.Clear() => throw new NotSupportedException();

    bool IList.Contains(object? value) => value is T item && _items.Contains(item);

    int IList.IndexOf(object? value) => value is T item ? _items.IndexOf(item) : -1;

    void IList.Insert(int index, object? value) => throw new NotSupportedException();

    void IList.Remove(object? value) => throw new NotSupportedException();

    void IList.RemoveAt(int index) => throw new NotSupportedException();

    void ICollection.CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
}
