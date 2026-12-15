using InvoiceValidation.Domain.Enums;

namespace InvoiceValidation.Domain.Entities;

public abstract class BaseEntity
{
    public Guid Id { get; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;

    protected static Guid RequireId(Guid id) =>
        id != Guid.Empty ? id : throw new ArgumentException("An identifier is required.", nameof(id));

    protected static string RequireText(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return value;
    }
}
