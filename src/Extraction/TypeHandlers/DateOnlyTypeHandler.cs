using System.Data;
using Dapper;

namespace MCProHistoryMigration.Extraction.TypeHandlers;

public class DateOnlyTypeHandler : SqlMapper.TypeHandler<DateOnly>
{
    public override DateOnly Parse(object value)
    {
        if (value is DateTime dateTime)
        {
            return DateOnly.FromDateTime(dateTime);
        }
        
        if (value is DateOnly dateOnly)
        {
            return dateOnly;
        }
        
        throw new DataException($"Cannot convert {value?.GetType().Name ?? "null"} to DateOnly");
    }

    public override void SetValue(IDbDataParameter parameter, DateOnly value)
    {
        parameter.DbType = DbType.Date;
        parameter.Value = value.ToDateTime(TimeOnly.MinValue);
    }
}

public class NullableDateOnlyTypeHandler : SqlMapper.TypeHandler<DateOnly?>
{
    public override DateOnly? Parse(object value)
    {
        if (value == null || value is DBNull)
        {
            return null;
        }
        
        if (value is DateTime dateTime)
        {
            return DateOnly.FromDateTime(dateTime);
        }
        
        if (value is DateOnly dateOnly)
        {
            return dateOnly;
        }
        
        throw new DataException($"Cannot convert {value.GetType().Name} to DateOnly?");
    }

    public override void SetValue(IDbDataParameter parameter, DateOnly? value)
    {
        parameter.DbType = DbType.Date;
        parameter.Value = value?.ToDateTime(TimeOnly.MinValue) ?? (object)DBNull.Value;
    }
}