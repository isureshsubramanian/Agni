namespace Agni.Web.Access;

internal sealed class PasswordQueue(int places)
{
    internal const int MostWaiting = 200;

    private readonly Lock _gate = new();
    private readonly PasswordLane _visitors = new();
    private readonly PasswordLane _known = new();
    private int _free = places;
    private bool _visitorsNext;

    internal async ValueTask<bool> EnterAsync(PasswordOwner owner, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PasswordLane lane = owner.Known ? _known : _visitors;
        var place = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_free > 0)
            {
                _free--;
                return true;
            }

            if (lane.Count >= MostWaiting && !lane.MakeRoomFor(owner.Name))
            {
                return false;
            }

            lane.Add(owner.Name, place);
        }

        using CancellationTokenRegistration leaving = cancellationToken.UnsafeRegister(_ => GiveUp(lane, owner.Name, place, cancellationToken), null);
        return await place.Task.ConfigureAwait(false);
    }

    internal void Leave()
    {
        lock (_gate)
        {
            PasswordLane first = _visitorsNext ? _visitors : _known;
            PasswordLane second = _visitorsNext ? _known : _visitors;
            _visitorsNext = !_visitorsNext;
            if ((first.Next() ?? second.Next()) is { } next)
            {
                next.SetResult(true);
            }
            else
            {
                _free++;
            }
        }
    }

    private void GiveUp(PasswordLane lane, string owner, TaskCompletionSource<bool> place, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (lane.Remove(owner, place))
            {
                place.SetCanceled(cancellationToken);
            }
        }
    }
}
