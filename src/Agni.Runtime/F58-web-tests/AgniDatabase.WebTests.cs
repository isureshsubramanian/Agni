using System.Data.Common;
using System.Globalization;

namespace Agni.Runtime;

public sealed record TestPerson(long Number, string Id);

public sealed partial class AgniDatabase
{
    private const string TestPersonMark = "agni_person";

    public async Task<TestPerson?> KeepTestPersonAsync(string name, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(id);
        if (session.Outer is null)
        {
            throw new InvalidOperationException("A person of a test is kept only in the test database.");
        }

        return Engine == "sqlite"
            ? await Task.Run(() => KeepPersonAsync(name, id, cancellationToken), cancellationToken).ConfigureAwait(false)
            : await KeepPersonAsync(name, id, cancellationToken).ConfigureAwait(false);
    }

    private string TestPeopleTable => Engine switch
    {
        "postgresql" => "select count(*) from pg_catalog.pg_class where oid = to_regclass('agni_people')",
        "sqlserver" => "select count(*) from sys.tables where object_id = object_id('agni_people')",
        _ => "select count(*) from sqlite_master where type = 'table' and name = 'agni_people'",
    };

    private async Task<TestPerson?> KeepPersonAsync(string name, string id, CancellationToken stop)
    {
        Lease lease = await Take(TestPersonMark, stop).ConfigureAwait(false);
        await lease.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            using var interrupt = session.Driver.Interrupt(lease.Connection, stop);
            await using (DbCommand look = Prepare(lease.Connection, lease.Transaction, TestPeopleTable))
            {
                object? found = await look.ExecuteScalarAsync(stop).ConfigureAwait(false);
                if (Convert.ToInt64(found, CultureInfo.InvariantCulture) == 0)
                {
                    return null;
                }
            }

            if (await FindPersonAsync(lease, name, stop).ConfigureAwait(false) is not { } person)
            {
                string at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
                string text = "insert into agni_people (person_id, account_name, password_hash, sealed_phone, last_phone_step, credential_version, challenge_version, created_at) values ("
                    + session.Driver.Marker(1) + ", " + session.Driver.Marker(2) + ", '', '', -1, " + session.Driver.Marker(3) + ", " + session.Driver.Marker(4) + ", " + at + ")";
                await using (DbCommand insert = Prepare(lease.Connection, lease.Transaction, text))
                {
                    AddValues(insert.Parameters, [id, name, Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N")]);
                    await insert.ExecuteNonQueryAsync(stop).ConfigureAwait(false);
                }

                person = await FindPersonAsync(lease, name, stop).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The test database did not keep the person of the test.");
            }

            await lease.Finish(save: true, stop).ConfigureAwait(false);
            return person;
        }
        finally
        {
            try
            {
                if (!lease.Closed)
                {
                    await lease.Finish(save: false, CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally
            {
                lease.Gate.Release();
            }
        }
    }

    private async Task<TestPerson?> FindPersonAsync(Lease lease, string name, CancellationToken stop)
    {
        await using DbCommand find = Prepare(lease.Connection, lease.Transaction, "select person_number, person_id from agni_people where account_name = " + session.Driver.Marker(1));
        AddValues(find.Parameters, [name]);
        await using DbDataReader reader = await find.ExecuteReaderAsync(stop).ConfigureAwait(false);
        return await reader.ReadAsync(stop).ConfigureAwait(false) ? new TestPerson(reader.GetInt64(0), reader.GetString(1)) : null;
    }
}
