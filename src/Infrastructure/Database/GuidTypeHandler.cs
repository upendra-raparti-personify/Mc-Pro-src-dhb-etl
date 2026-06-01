using System.Data;
using Dapper;

namespace MCProHistoryMigration.Infrastructure.Database;

/// <summary>
/// Tells Dapper how to convert CHAR(36) strings from MySQL into System.Guid and back.
/// MySQL stores GUIDs as CHAR(36); Dapper cannot auto-convert string → Guid.
/// Register once at startup:
///   SqlMapper.AddTypeHandler(new GuidTypeHandler());
///   SqlMapper.AddTypeHandler(new NullableGuidTypeHandler());
/// </summary>
public sealed class GuidTypeHandler : SqlMapper.TypeHandler<Guid>
{
    public override Guid Parse(object value) =>
        value switch
        {
            Guid g   => g,
            string s => Guid.Parse(s),
            _        => throw new InvalidCastException($"Cannot convert {value?.GetType()} to Guid")
        };

    public override void SetValue(IDbDataParameter parameter, Guid value)
    {
        parameter.DbType = DbType.String;
        parameter.Value  = value.ToString();
    }
}

public sealed class NullableGuidTypeHandler : SqlMapper.TypeHandler<Guid?>
{
    public override Guid? Parse(object value) =>
        value is null or DBNull
            ? null
            : value switch
            {
                Guid g   => g,
                string s => Guid.TryParse(s, out var g2) ? g2 : null,
                _        => throw new InvalidCastException($"Cannot convert {value?.GetType()} to Guid?")
            };

    public override void SetValue(IDbDataParameter parameter, Guid? value)
    {
        parameter.DbType = DbType.String;
        parameter.Value  = value.HasValue ? value.Value.ToString() : DBNull.Value;
    }
}
