using System.Net;
using System.Net.Sockets;

namespace Agni.Web;

public sealed class ListenRefusedException : Exception
{
    public ListenRefusedException()
        : this("the server cannot listen")
    {
    }

    public ListenRefusedException(string message)
        : base(message)
    {
    }

    public ListenRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ListenRefusedException(EndPoint endpoint, SocketException refused)
        : base(Reason(endpoint, refused), refused)
    {
    }

    private static string Reason(EndPoint endpoint, SocketException refused)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(refused);
        return refused.SocketErrorCode switch
        {
            SocketError.AddressAlreadyInUse => "another program already uses " + endpoint + "; stop that program or set WEB_LISTEN to a free address, such as 127.0.0.1:9000",
            SocketError.AddressNotAvailable or SocketError.AddressFamilyNotSupported =>
                "this machine does not have the address of " + endpoint + "; set WEB_LISTEN to one it has, such as 127.0.0.1:9000",
            SocketError.AccessDenied => "this program may not listen on " + endpoint + "; set WEB_LISTEN to another port, such as 127.0.0.1:9000",
            _ => "the machine refused to listen on " + endpoint + "; set WEB_LISTEN to another address, such as 127.0.0.1:9000",
        };
    }
}
