using System.ComponentModel.DataAnnotations;
using Wefaaq.Dal.Interfaces;

namespace Wefaaq.Dal.Entities;

/// <summary>
/// Salary payment entity (صرف راتب). Records what an employee actually received for one
/// salary month — the "salary sent" action on the salaries page.
///
/// The amount need not match the month's net: paying more leaves the employee owing the
/// difference, paying less leaves the company owing it, and both roll into the employee's
/// running balance across months (like rent payments against rent dues).
///
/// A payment is attributed to the salary month in <see cref="Year"/>/<see cref="Month"/>,
/// not to the month of <see cref="PaymentDate"/> — October's salary handed over on
/// November 2nd still settles October.
///
/// Belongs to exactly one employee — either a system User or an ExternalEmployee (XOR,
/// enforced by a check constraint), mirroring <see cref="EmployeeLoan"/>.
/// </summary>
public class EmployeeSalaryPayment : ISoftDeletable
{
    /// <summary>
    /// Unique identifier
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Year of the salary month this payment settles
    /// </summary>
    public int Year { get; set; }

    /// <summary>
    /// Month (1-12) of the salary month this payment settles
    /// </summary>
    public int Month { get; set; }

    /// <summary>
    /// Amount actually handed to the employee
    /// </summary>
    [Required]
    public decimal Amount { get; set; }

    /// <summary>
    /// Optional note
    /// </summary>
    [MaxLength(500)]
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// When the money was handed over (defaults to the moment of creation). Informational —
    /// the salary month is <see cref="Year"/>/<see cref="Month"/>.
    /// </summary>
    public DateTime PaymentDate { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// System user this payment belongs to (null for external employees)
    /// </summary>
    public int? UserId { get; set; }

    /// <summary>
    /// Navigation property to the system user
    /// </summary>
    public virtual User? User { get; set; }

    /// <summary>
    /// External employee this payment belongs to (null for system users)
    /// </summary>
    public Guid? ExternalEmployeeId { get; set; }

    /// <summary>
    /// Navigation property to the external employee
    /// </summary>
    public virtual ExternalEmployee? ExternalEmployee { get; set; }

    /// <summary>
    /// Record creation timestamp
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Last update timestamp
    /// </summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Indicates if the payment is soft deleted
    /// </summary>
    public bool IsDeleted { get; set; }

    /// <summary>
    /// Timestamp when the payment was soft deleted
    /// </summary>
    public DateTime? DeletedAt { get; set; }
}
