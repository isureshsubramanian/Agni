using System.Data.Common;

namespace Agni.Web.Tests.Tables;

internal sealed class ServerFailure(int number) : DbException("The duplicate key value is (account:key).")
{
    public int Number { get; } = number;
}
