namespace Agni.Web.Access;

internal sealed class PasswordLane
{
    private readonly LinkedList<(string Owner, List<TaskCompletionSource<bool>> Places)> _turns = [];
    private readonly Dictionary<string, LinkedListNode<(string Owner, List<TaskCompletionSource<bool>> Places)>> _owners = new(StringComparer.Ordinal);

    internal int Count { get; private set; }

    internal void Add(string owner, TaskCompletionSource<bool> place)
    {
        if (!_owners.TryGetValue(owner, out var node))
        {
            node = _turns.AddLast((owner, []));
            _owners[owner] = node;
        }

        node.Value.Places.Add(place);
        Count++;
    }

    internal TaskCompletionSource<bool>? Next()
    {
        if (_turns.First is not { } node)
        {
            return null;
        }

        TaskCompletionSource<bool> next = node.Value.Places[0];
        _turns.RemoveFirst();
        _turns.AddLast(node);
        Remove(node.Value.Owner, next);
        return next;
    }

    internal bool Remove(string owner, TaskCompletionSource<bool> place)
    {
        if (!_owners.TryGetValue(owner, out var node) || !node.Value.Places.Remove(place))
        {
            return false;
        }

        Count--;
        if (node.Value.Places.Count == 0)
        {
            _turns.Remove(node);
            _owners.Remove(owner);
        }

        return true;
    }

    internal bool MakeRoomFor(string owner)
    {
        int own = _owners.TryGetValue(owner, out var node) ? node.Value.Places.Count : 0;
        (string longest, List<TaskCompletionSource<bool>> places) = _turns.MaxBy(static turn => turn.Places.Count);
        if (places is null || places.Count <= own + 1)
        {
            return false;
        }

        TaskCompletionSource<bool> last = places[^1];
        Remove(longest, last);
        last.SetResult(false);
        return true;
    }
}
