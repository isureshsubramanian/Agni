using System.Data.Common;

namespace Agni.Web.Tests.Tables;

internal sealed class PostgresFailure(string state) : DbException("The pretend PostgreSQL database refused the command.")
{
    public override string SqlState { get; } = state;
}
