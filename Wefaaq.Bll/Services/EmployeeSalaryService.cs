using AutoMapper;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wefaaq.Bll.DTOs;
using Wefaaq.Bll.Interfaces;
using Wefaaq.Dal;
using Wefaaq.Dal.Entities;

namespace Wefaaq.Bll.Services;

/// <summary>
/// Employee salaries service implementation (رواتب الموظفين).
///
/// An "employee" is either an active system user or an ExternalEmployee — external
/// employees are payroll-only rows with no account, no email and no role. Every figure
/// on the page is scoped to one calendar month, with the month boundaries resolved in
/// the business timezone (Asia/Riyadh) so they agree with the payments/costs pages.
/// </summary>
public class EmployeeSalaryService : IEmployeeSalaryService
{
    private readonly WefaaqContext _context;
    private readonly IMapper _mapper;
    private readonly IValidator<ExternalEmployeeCreateDto> _externalValidator;
    private readonly IValidator<EmployeeDeductionCreateDto> _deductionValidator;
    private readonly IValidator<EmployeeLoanCreateDto> _loanValidator;
    private readonly IValidator<EmployeeSalaryPaymentCreateDto> _paymentValidator;
    private readonly ILogger<EmployeeSalaryService> _logger;

    public EmployeeSalaryService(
        WefaaqContext context,
        IMapper mapper,
        IValidator<ExternalEmployeeCreateDto> externalValidator,
        IValidator<EmployeeDeductionCreateDto> deductionValidator,
        IValidator<EmployeeLoanCreateDto> loanValidator,
        IValidator<EmployeeSalaryPaymentCreateDto> paymentValidator,
        ILogger<EmployeeSalaryService> logger)
    {
        _context = context;
        _mapper = mapper;
        _externalValidator = externalValidator;
        _deductionValidator = deductionValidator;
        _loanValidator = loanValidator;
        _paymentValidator = paymentValidator;
        _logger = logger;
    }

    public async Task<IEnumerable<EmployeeSalaryRowDto>> GetMonthlyAsync(int year, int month)
    {
        var (monthStart, monthEnd) = MonthBounds(year, month);

        // System users — profit comes from their own Profit-type payment rows for the month.
        // Projected into anonymous types first so the id-to-string conversion happens in memory,
        // not in SQL.
        var users = await _context.Users
            .Where(u => u.IsActive)
            .Select(u => new
            {
                u.Id,
                u.Name,
                u.Email,
                u.Salary,
                u.ProfitPercentage,
                ProfitBase = _context.UserPayments
                    .Where(p => p.UserId == u.Id
                        && p.Type == UserPaymentType.Profit
                        && p.CreatedAt >= monthStart && p.CreatedAt < monthEnd)
                    .Sum(p => (decimal?)p.Amount) ?? 0m,
                Deduction = _context.EmployeeDeductions
                    .Where(d => d.UserId == u.Id
                        && d.DeductionDate >= monthStart && d.DeductionDate < monthEnd)
                    .Sum(d => (decimal?)d.Amount) ?? 0m,
                Loan = _context.EmployeeLoans
                    .Where(l => l.UserId == u.Id
                        && l.LoanDate >= monthStart && l.LoanDate < monthEnd)
                    .Sum(l => (decimal?)l.Amount) ?? 0m,
                Paid = _context.EmployeeSalaryPayments
                    .Where(p => p.UserId == u.Id && p.Year == year && p.Month == month)
                    .Sum(p => (decimal?)p.Amount) ?? 0m
            })
            .ToListAsync();

        var userRows = users.Select(u => new EmployeeSalaryRowDto
        {
            Type = EmployeeRefType.User,
            Id = u.Id.ToString(),
            Name = u.Name ?? u.Email,
            Email = u.Email,
            Salary = u.Salary,
            ProfitPercentage = u.ProfitPercentage,
            ProfitBase = u.ProfitBase,
            Deduction = u.Deduction,
            Loan = u.Loan,
            Paid = u.Paid
        });

        // External employees — payroll only, so no profit history to draw on.
        var externals = await _context.ExternalEmployees
            .Select(e => new
            {
                e.Id,
                e.Name,
                e.Salary,
                Deduction = _context.EmployeeDeductions
                    .Where(d => d.ExternalEmployeeId == e.Id
                        && d.DeductionDate >= monthStart && d.DeductionDate < monthEnd)
                    .Sum(d => (decimal?)d.Amount) ?? 0m,
                Loan = _context.EmployeeLoans
                    .Where(l => l.ExternalEmployeeId == e.Id
                        && l.LoanDate >= monthStart && l.LoanDate < monthEnd)
                    .Sum(l => (decimal?)l.Amount) ?? 0m,
                Paid = _context.EmployeeSalaryPayments
                    .Where(p => p.ExternalEmployeeId == e.Id && p.Year == year && p.Month == month)
                    .Sum(p => (decimal?)p.Amount) ?? 0m
            })
            .ToListAsync();

        var externalRows = externals.Select(e => new EmployeeSalaryRowDto
        {
            Type = EmployeeRefType.External,
            Id = e.Id.ToString(),
            Name = e.Name,
            Email = null,
            Salary = e.Salary,
            ProfitPercentage = 0m,
            ProfitBase = 0m,
            Deduction = e.Deduction,
            Loan = e.Loan,
            Paid = e.Paid
        });

        var rows = userRows.Concat(externalRows).ToList();
        foreach (var row in rows)
        {
            FillDerived(row);
        }

        return rows.OrderBy(r => r.Name).ToList();
    }

    public async Task<EmployeeSalaryDetailsDto?> GetDetailsAsync(string type, string id, int year, int month)
    {
        var (monthStart, monthEnd) = MonthBounds(year, month);
        EmployeeSalaryDetailsDto details;

        if (IsExternal(type))
        {
            var employeeId = ParseExternalId(id);
            var employee = await _context.ExternalEmployees.FirstOrDefaultAsync(e => e.Id == employeeId);
            if (employee == null)
            {
                return null;
            }

            details = new EmployeeSalaryDetailsDto
            {
                Type = EmployeeRefType.External,
                Id = employee.Id.ToString(),
                Name = employee.Name,
                Salary = employee.Salary
            };
        }
        else
        {
            var userId = ParseUserId(id);
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null)
            {
                return null;
            }

            details = new EmployeeSalaryDetailsDto
            {
                Type = EmployeeRefType.User,
                Id = user.Id.ToString(),
                Name = user.Name ?? user.Email,
                Email = user.Email,
                Salary = user.Salary,
                ProfitPercentage = user.ProfitPercentage,
                ProfitBase = await _context.UserPayments
                    .Where(p => p.UserId == user.Id
                        && p.Type == UserPaymentType.Profit
                        && p.CreatedAt >= monthStart && p.CreatedAt < monthEnd)
                    .SumAsync(p => (decimal?)p.Amount) ?? 0m
            };
        }

        details.Year = year;
        details.Month = month;

        // Deductions for the month, latest first.
        var deductions = await DeductionsQuery(details.Type, details.Id)
            .Where(d => d.DeductionDate >= monthStart && d.DeductionDate < monthEnd)
            .OrderByDescending(d => d.DeductionDate)
            .ToListAsync();

        details.Deductions = _mapper.Map<List<EmployeeDeductionDto>>(deductions);
        details.Deduction = deductions.Sum(d => d.Amount);

        // Loans for the month, latest first — a separate history from deductions.
        var loans = await LoansQuery(details.Type, details.Id)
            .Where(l => l.LoanDate >= monthStart && l.LoanDate < monthEnd)
            .OrderByDescending(l => l.LoanDate)
            .ToListAsync();

        details.Loans = _mapper.Map<List<EmployeeLoanDto>>(loans);
        details.Loan = loans.Sum(l => l.Amount);

        // The month's salary payments plus the running balance across every tracked month.
        await FillPaymentsAndBalanceAsync(details);

        FillDerived(details);

        return details;
    }

    public async Task<ExternalEmployeeDto> CreateExternalAsync(ExternalEmployeeCreateDto dto)
    {
        var validationResult = await _externalValidator.ValidateAsync(dto);
        if (!validationResult.IsValid)
        {
            throw new ValidationException(validationResult.Errors);
        }

        var employee = new ExternalEmployee
        {
            Id = Guid.NewGuid(),
            Name = dto.Name.Trim(),
            Salary = dto.Salary
        };

        _context.ExternalEmployees.Add(employee);
        await _context.SaveChangesAsync();

        _logger.LogInformation(
            "[EmployeeSalaries] Created external employee {EmployeeId} name={Name}", employee.Id, employee.Name);

        return _mapper.Map<ExternalEmployeeDto>(employee);
    }

    public async Task<bool> DeleteExternalAsync(Guid id)
    {
        var employee = await _context.ExternalEmployees.FirstOrDefaultAsync(e => e.Id == id);
        if (employee == null)
        {
            return false;
        }

        employee.IsDeleted = true;
        employee.DeletedAt = DateTime.UtcNow;

        // Their deductions go with them — nothing else references them.
        var deductions = await _context.EmployeeDeductions
            .Where(d => d.ExternalEmployeeId == id)
            .ToListAsync();
        foreach (var deduction in deductions)
        {
            deduction.IsDeleted = true;
            deduction.DeletedAt = DateTime.UtcNow;
        }

        var loans = await _context.EmployeeLoans
            .Where(l => l.ExternalEmployeeId == id)
            .ToListAsync();
        foreach (var loan in loans)
        {
            loan.IsDeleted = true;
            loan.DeletedAt = DateTime.UtcNow;
        }

        var payments = await _context.EmployeeSalaryPayments
            .Where(p => p.ExternalEmployeeId == id)
            .ToListAsync();
        foreach (var payment in payments)
        {
            payment.IsDeleted = true;
            payment.DeletedAt = DateTime.UtcNow;
        }

        await _context.SaveChangesAsync();
        return true;
    }

    public async Task<bool> UpdateSalaryAsync(string type, string id, decimal salary)
    {
        if (salary < 0m)
        {
            throw new ValidationException("Salary cannot be negative (لا يمكن أن يكون الراتب سالباً)");
        }

        if (IsExternal(type))
        {
            var employee = await _context.ExternalEmployees.FirstOrDefaultAsync(e => e.Id == ParseExternalId(id));
            if (employee == null)
            {
                return false;
            }
            employee.Salary = salary;
        }
        else
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == ParseUserId(id));
            if (user == null)
            {
                return false;
            }
            user.Salary = salary;
        }

        await _context.SaveChangesAsync();
        return true;
    }

    public async Task<EmployeeDeductionDto> AddDeductionAsync(EmployeeDeductionCreateDto dto)
    {
        var validationResult = await _deductionValidator.ValidateAsync(dto);
        if (!validationResult.IsValid)
        {
            throw new ValidationException(validationResult.Errors);
        }

        var deduction = new EmployeeDeduction
        {
            Id = Guid.NewGuid(),
            Amount = dto.Amount,
            Description = dto.Description?.Trim() ?? string.Empty,
            // Blank date → record it against the moment of creation.
            DeductionDate = dto.DeductionDate ?? DateTime.UtcNow
        };

        if (IsExternal(dto.Type))
        {
            var employeeId = ParseExternalId(dto.Id);
            var exists = await _context.ExternalEmployees.AnyAsync(e => e.Id == employeeId);
            if (!exists)
            {
                throw new ValidationException("External employee not found (الموظف الخارجي غير موجود)");
            }
            deduction.ExternalEmployeeId = employeeId;
        }
        else
        {
            var userId = ParseUserId(dto.Id);
            var exists = await _context.Users.AnyAsync(u => u.Id == userId);
            if (!exists)
            {
                throw new ValidationException("User not found (المستخدم غير موجود)");
            }
            deduction.UserId = userId;
        }

        _context.EmployeeDeductions.Add(deduction);
        await _context.SaveChangesAsync();

        _logger.LogInformation(
            "[EmployeeSalaries] Added deduction {DeductionId} type={Type} employee={EmployeeId} amount={Amount}",
            deduction.Id, dto.Type, dto.Id, deduction.Amount);

        return _mapper.Map<EmployeeDeductionDto>(deduction);
    }

    public async Task<bool> DeleteDeductionAsync(Guid id)
    {
        var deduction = await _context.EmployeeDeductions.FirstOrDefaultAsync(d => d.Id == id);
        if (deduction == null)
        {
            return false;
        }

        deduction.IsDeleted = true;
        deduction.DeletedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        return true;
    }

    public async Task<EmployeeLoanDto> AddLoanAsync(EmployeeLoanCreateDto dto)
    {
        var validationResult = await _loanValidator.ValidateAsync(dto);
        if (!validationResult.IsValid)
        {
            throw new ValidationException(validationResult.Errors);
        }

        var loan = new EmployeeLoan
        {
            Id = Guid.NewGuid(),
            Amount = dto.Amount,
            Description = dto.Description?.Trim() ?? string.Empty,
            // Blank date → record it against the moment of creation.
            LoanDate = dto.LoanDate ?? DateTime.UtcNow
        };

        if (IsExternal(dto.Type))
        {
            var employeeId = ParseExternalId(dto.Id);
            var exists = await _context.ExternalEmployees.AnyAsync(e => e.Id == employeeId);
            if (!exists)
            {
                throw new ValidationException("External employee not found (الموظف الخارجي غير موجود)");
            }
            loan.ExternalEmployeeId = employeeId;
        }
        else
        {
            var userId = ParseUserId(dto.Id);
            var exists = await _context.Users.AnyAsync(u => u.Id == userId);
            if (!exists)
            {
                throw new ValidationException("User not found (المستخدم غير موجود)");
            }
            loan.UserId = userId;
        }

        _context.EmployeeLoans.Add(loan);
        await _context.SaveChangesAsync();

        _logger.LogInformation(
            "[EmployeeSalaries] Added loan {LoanId} type={Type} employee={EmployeeId} amount={Amount}",
            loan.Id, dto.Type, dto.Id, loan.Amount);

        return _mapper.Map<EmployeeLoanDto>(loan);
    }

    public async Task<bool> DeleteLoanAsync(Guid id)
    {
        var loan = await _context.EmployeeLoans.FirstOrDefaultAsync(l => l.Id == id);
        if (loan == null)
        {
            return false;
        }

        loan.IsDeleted = true;
        loan.DeletedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        return true;
    }

    public async Task<EmployeeSalaryPaymentDto> AddPaymentAsync(EmployeeSalaryPaymentCreateDto dto)
    {
        var validationResult = await _paymentValidator.ValidateAsync(dto);
        if (!validationResult.IsValid)
        {
            throw new ValidationException(validationResult.Errors);
        }

        // A month that hasn't started has no salary to send yet — an advance is a loan.
        var now = BusinessNow();
        if (ToPeriod(dto.Year, dto.Month) > ToPeriod(now.Year, now.Month))
        {
            throw new ValidationException(
                "Cannot record a salary payment for a future month (لا يمكن صرف راتب لشهر لم يبدأ بعد)");
        }

        var payment = new EmployeeSalaryPayment
        {
            Id = Guid.NewGuid(),
            Year = dto.Year,
            Month = dto.Month,
            Amount = dto.Amount,
            Description = dto.Description?.Trim() ?? string.Empty,
            // Blank date → record it against the moment of creation.
            PaymentDate = dto.PaymentDate ?? DateTime.UtcNow
        };

        if (IsExternal(dto.Type))
        {
            var employeeId = ParseExternalId(dto.Id);
            var exists = await _context.ExternalEmployees.AnyAsync(e => e.Id == employeeId);
            if (!exists)
            {
                throw new ValidationException("External employee not found (الموظف الخارجي غير موجود)");
            }
            payment.ExternalEmployeeId = employeeId;
        }
        else
        {
            var userId = ParseUserId(dto.Id);
            var exists = await _context.Users.AnyAsync(u => u.Id == userId);
            if (!exists)
            {
                throw new ValidationException("User not found (المستخدم غير موجود)");
            }
            payment.UserId = userId;
        }

        _context.EmployeeSalaryPayments.Add(payment);
        await _context.SaveChangesAsync();

        _logger.LogInformation(
            "[EmployeeSalaries] Added salary payment {PaymentId} type={Type} employee={EmployeeId} period={Year}-{Month} amount={Amount}",
            payment.Id, dto.Type, dto.Id, payment.Year, payment.Month, payment.Amount);

        return _mapper.Map<EmployeeSalaryPaymentDto>(payment);
    }

    public async Task<bool> DeletePaymentAsync(Guid id)
    {
        var payment = await _context.EmployeeSalaryPayments.FirstOrDefaultAsync(p => p.Id == id);
        if (payment == null)
        {
            return false;
        }

        payment.IsDeleted = true;
        payment.DeletedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        return true;
    }

    // Helpers ────────────────────────────────────────────────────────────────

    /// <summary>
    /// UTC half-open range [start, end) covering the requested calendar month as the
    /// business timezone sees it — same convention as the payments summaries.
    /// </summary>
    private static (DateTime Start, DateTime End) MonthBounds(int year, int month)
    {
        if (month < 1 || month > 12)
        {
            throw new ValidationException("Month must be between 1 and 12 (الشهر يجب أن يكون بين 1 و 12)");
        }
        if (year < 2000 || year > 2999)
        {
            throw new ValidationException("Year is out of range (السنة خارج النطاق)");
        }

        var monthStartRiyadh = new DateTime(year, month, 1, 0, 0, 0);

        return (
            TimeZoneInfo.ConvertTimeToUtc(monthStartRiyadh, BusinessTimeZone),
            TimeZoneInfo.ConvertTimeToUtc(monthStartRiyadh.AddMonths(1), BusinessTimeZone)
        );
    }

    private static readonly TimeZoneInfo BusinessTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Riyadh");

    private static DateTime ToBusinessTime(DateTime utc)
    {
        // EF hands these back as Kind=Utc thanks to UtcDateTimeConverter.
        var asUtc = utc.Kind == DateTimeKind.Utc
            ? utc
            : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(asUtc, BusinessTimeZone);
    }

    private static DateTime BusinessNow() => ToBusinessTime(DateTime.UtcNow);

    /// <summary>Months since year 0, so a period is one comparable integer.</summary>
    private static int ToPeriod(int year, int month) => year * 12 + (month - 1);

    private static (int Year, int Month) FromPeriod(int period) =>
        (period / 12, period % 12 + 1);

    /// <summary>The business-timezone month a stored UTC timestamp falls in.</summary>
    private static int PeriodOf(DateTime utc)
    {
        var local = ToBusinessTime(utc);
        return ToPeriod(local.Year, local.Month);
    }

    /// <summary>
    /// Fills the selected month's salary payments and the running balance.
    ///
    /// The balance covers every month from the first one with a salary payment recorded
    /// through the current month. Months before that were settled outside the system, so
    /// counting them would show salaries that were in fact paid as still owed. Until the
    /// first payment is recorded, only the current month is tracked — so the page always
    /// has the current month's row to record "salary sent" against.
    /// Each month owes its Net (Salary + Profit − Deduction − Loan) and is credited with its
    /// payments; overpaying a month makes the balance go negative (the employee owes),
    /// underpaying makes it positive (the company owes).
    ///
    /// Like the month view, every month uses the employee's current salary and profit
    /// percentage — neither keeps a history.
    /// </summary>
    private async Task FillPaymentsAndBalanceAsync(EmployeeSalaryDetailsDto details)
    {
        var payments = await PaymentsQuery(details.Type, details.Id).ToListAsync();

        var monthPayments = payments
            .Where(p => p.Year == details.Year && p.Month == details.Month)
            .OrderByDescending(p => p.PaymentDate)
            .ToList();

        details.Payments = _mapper.Map<List<EmployeeSalaryPaymentDto>>(monthPayments);
        details.Paid = monthPayments.Sum(p => p.Amount);

        var now = BusinessNow();
        var currentPeriod = ToPeriod(now.Year, now.Month);
        var startPeriod = payments.Count == 0
            ? currentPeriod
            : Math.Min(currentPeriod, payments.Min(p => ToPeriod(p.Year, p.Month)));
        var endPeriod = payments.Count == 0
            ? currentPeriod
            : Math.Max(currentPeriod, payments.Max(p => ToPeriod(p.Year, p.Month)));

        var (startYear, startMonth) = FromPeriod(startPeriod);
        var (endYear, endMonth) = FromPeriod(endPeriod);
        var rangeStart = MonthBounds(startYear, startMonth).Start;
        var rangeEnd = MonthBounds(endYear, endMonth).End;

        var deductions = await DeductionsQuery(details.Type, details.Id)
            .Where(d => d.DeductionDate >= rangeStart && d.DeductionDate < rangeEnd)
            .Select(d => new { d.DeductionDate, d.Amount })
            .ToListAsync();
        var deductionByPeriod = deductions
            .GroupBy(d => PeriodOf(d.DeductionDate))
            .ToDictionary(g => g.Key, g => g.Sum(d => d.Amount));

        var loans = await LoansQuery(details.Type, details.Id)
            .Where(l => l.LoanDate >= rangeStart && l.LoanDate < rangeEnd)
            .Select(l => new { l.LoanDate, l.Amount })
            .ToListAsync();
        var loanByPeriod = loans
            .GroupBy(l => PeriodOf(l.LoanDate))
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount));

        // Only system users earn profit — from their own Profit-type payment rows.
        var profitBaseByPeriod = new Dictionary<int, decimal>();
        if (!IsExternal(details.Type))
        {
            var userId = ParseUserId(details.Id);
            var profitRows = await _context.UserPayments
                .Where(p => p.UserId == userId
                    && p.Type == UserPaymentType.Profit
                    && p.CreatedAt >= rangeStart && p.CreatedAt < rangeEnd)
                .Select(p => new { p.CreatedAt, p.Amount })
                .ToListAsync();
            profitBaseByPeriod = profitRows
                .GroupBy(p => PeriodOf(p.CreatedAt))
                .ToDictionary(g => g.Key, g => g.Sum(p => p.Amount));
        }

        var paidByPeriod = payments
            .GroupBy(p => ToPeriod(p.Year, p.Month))
            .ToDictionary(g => g.Key, g => g.Sum(p => p.Amount));

        var months = new List<EmployeeSalaryMonthDto>();
        for (var period = endPeriod; period >= startPeriod; period--)
        {
            var (year, month) = FromPeriod(period);
            var row = new EmployeeSalaryMonthDto
            {
                Year = year,
                Month = month,
                Salary = details.Salary,
                Profit = Math.Round(
                    profitBaseByPeriod.GetValueOrDefault(period) * details.ProfitPercentage / 100m, 2),
                Deduction = deductionByPeriod.GetValueOrDefault(period),
                Loan = loanByPeriod.GetValueOrDefault(period),
                Paid = paidByPeriod.GetValueOrDefault(period),
            };
            row.Net = row.Salary + row.Profit - row.Deduction - row.Loan;
            row.Remaining = row.Net - row.Paid;
            months.Add(row);
        }

        details.Months = months;
        details.BalanceStartYear = startYear;
        details.BalanceStartMonth = startMonth;
        details.TotalDue = months.Sum(m => m.Net);
        details.TotalPaid = months.Sum(m => m.Paid);
        details.TotalRemaining = details.TotalDue - details.TotalPaid;
    }

    /// <summary>Profit cut and net pay are always derived, never stored.</summary>
    private static void FillDerived(EmployeeSalaryRowDto row)
    {
        row.Profit = Math.Round(row.ProfitBase * row.ProfitPercentage / 100m, 2);
        // A loan carries no interest — it comes off the month's pay exactly like a deduction.
        row.Net = row.Salary + row.Profit - row.Deduction - row.Loan;
        // What's left to hand over for the month; negative when the employee took extra.
        row.Remaining = row.Net - row.Paid;
    }

    private IQueryable<EmployeeDeduction> DeductionsQuery(string type, string id)
    {
        if (IsExternal(type))
        {
            var employeeId = ParseExternalId(id);
            return _context.EmployeeDeductions.Where(d => d.ExternalEmployeeId == employeeId);
        }

        var userId = ParseUserId(id);
        return _context.EmployeeDeductions.Where(d => d.UserId == userId);
    }

    private IQueryable<EmployeeLoan> LoansQuery(string type, string id)
    {
        if (IsExternal(type))
        {
            var employeeId = ParseExternalId(id);
            return _context.EmployeeLoans.Where(l => l.ExternalEmployeeId == employeeId);
        }

        var userId = ParseUserId(id);
        return _context.EmployeeLoans.Where(l => l.UserId == userId);
    }

    private IQueryable<EmployeeSalaryPayment> PaymentsQuery(string type, string id)
    {
        if (IsExternal(type))
        {
            var employeeId = ParseExternalId(id);
            return _context.EmployeeSalaryPayments.Where(p => p.ExternalEmployeeId == employeeId);
        }

        var userId = ParseUserId(id);
        return _context.EmployeeSalaryPayments.Where(p => p.UserId == userId);
    }

    private static bool IsExternal(string? type) =>
        string.Equals(type, EmployeeRefType.External, StringComparison.OrdinalIgnoreCase);

    private static Guid ParseExternalId(string id) =>
        Guid.TryParse(id, out var guid)
            ? guid
            : throw new ValidationException("Invalid external employee id (معرف الموظف الخارجي غير صالح)");

    private static int ParseUserId(string id) =>
        int.TryParse(id, out var userId)
            ? userId
            : throw new ValidationException("Invalid user id (معرف المستخدم غير صالح)");
}
