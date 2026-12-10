using Microsoft.EntityFrameworkCore;
using Wefaaq.Dal.Conventions;
using Wefaaq.Dal.Entities;

namespace Wefaaq.Dal;

/// <summary>
/// Wefaaq database context
/// </summary>
public class WefaaqContext : DbContext
{
    public WefaaqContext(DbContextOptions<WefaaqContext> options) : base(options)
    {
    }

    /// <summary>
    /// Clients table (العملاء)
    /// </summary>
    public DbSet<Client> Clients { get; set; }

    /// <summary>
    /// Organizations table (المؤسسات)
    /// </summary>
    public DbSet<Organization> Organizations { get; set; }

    /// <summary>
    /// Organization records table (سجلات المؤسسات)
    /// </summary>
    public DbSet<OrganizationRecord> OrganizationRecords { get; set; }

    /// <summary>
    /// Organization licenses table (تراخيص المؤسسات)
    /// </summary>
    public DbSet<OrganizationLicense> OrganizationLicenses { get; set; }

    /// <summary>
    /// Organization workers table (عمال المؤسسات)
    /// </summary>
    public DbSet<OrganizationWorker> OrganizationWorkers { get; set; }

    /// <summary>
    /// Organization cars table (سيارات المؤسسات)
    /// </summary>
    public DbSet<OrganizationCar> OrganizationCars { get; set; }

    /// <summary>
    /// Users table (for authentication)
    /// </summary>
    public DbSet<User> Users { get; set; }

    /// <summary>
    /// Roles table (for authorization)
    /// </summary>
    public DbSet<Role> Roles { get; set; }

    /// <summary>
    /// External workers table (عمال خارجيين)
    /// </summary>
    public DbSet<ExternalWorker> ExternalWorkers { get; set; }

    /// <summary>
    /// Organization usernames table (اسماء المستخدمين للمؤسسات)
    /// </summary>
    public DbSet<OrganizationUsername> OrganizationUsernames { get; set; }

    /// <summary>
    /// Client branches table (فروع العملاء)
    /// </summary>
    public DbSet<ClientBranch> ClientBranches { get; set; }

    /// <summary>
    /// User payments table (مدفوعات المستخدمين)
    /// </summary>
    public DbSet<UserPayment> UserPayments { get; set; }

    /// <summary>
    /// Client operations table (عمليات العملاء)
    /// </summary>
    public DbSet<ClientOperation> ClientOperations { get; set; }

    /// <summary>
    /// Business costs / expenses table (المصروفات)
    /// </summary>
    public DbSet<Cost> Costs { get; set; }

    /// <summary>
    /// External employees table (الموظفون الخارجيون)
    /// </summary>
    public DbSet<ExternalEmployee> ExternalEmployees { get; set; }

    /// <summary>
    /// Employee salary deductions table (خصومات الموظفين)
    /// </summary>
    public DbSet<EmployeeDeduction> EmployeeDeductions { get; set; }

    /// <summary>
    /// Employee loans table (سلف الموظفين)
    /// </summary>
    public DbSet<EmployeeLoan> EmployeeLoans { get; set; }

    /// <summary>
    /// Employee salary payments table (الرواتب المصروفة)
    /// </summary>
    public DbSet<EmployeeSalaryPayment> EmployeeSalaryPayments { get; set; }

    /// <summary>
    /// Rent agreements table (الإيجارات)
    /// </summary>
    public DbSet<Rent> Rents { get; set; }

    /// <summary>
    /// Monthly rent dues table (قيم الإيجار الشهرية)
    /// </summary>
    public DbSet<RentCharge> RentCharges { get; set; }

    /// <summary>
    /// Rent payments table (دفعات الإيجار)
    /// </summary>
    public DbSet<RentPayment> RentPayments { get; set; }

    /// <summary>
    /// Per-user page permissions table (صلاحيات المستخدمين)
    /// </summary>
    public DbSet<UserPagePermission> UserPagePermissions { get; set; }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);

        // Every DateTime / DateTime? column in the model is treated as UTC on read so callers
        // get Kind=Utc instead of Unspecified — see UtcDateTimeConverter for the full rationale.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcNullableDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Configure Client entity
        modelBuilder.Entity<Client>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Email).IsRequired().HasMaxLength(255);
            entity.Property(e => e.PhoneNumber).HasMaxLength(20);
            entity.Property(e => e.Balance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Index for email uniqueness
            entity.HasIndex(e => e.Email).IsUnique();

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure Organization entity with one-to-many relationship to Client
        modelBuilder.Entity<Organization>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(255);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // One-to-many relationship: Client has many Organizations (nullable)
            // Using NoAction to avoid cascade cycle: Client -> ClientBranch -> Organizations
            entity.HasOne(e => e.Client)
                .WithMany(e => e.Organizations)
                .HasForeignKey(e => e.ClientId)
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired(false);

            // One-to-many relationship: ClientBranch has many Organizations (nullable)
            entity.HasOne(e => e.ClientBranch)
                .WithMany(e => e.Organizations)
                .HasForeignKey(e => e.ClientBranchId)
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired(false);

            // CHECK constraint: must have either ClientId OR ClientBranchId (not both, not neither)
            entity.ToTable(t => t.HasCheckConstraint(
                "CK_Organization_Client_XOR_Branch",
                "([ClientId] IS NOT NULL AND [ClientBranchId] IS NULL) OR ([ClientId] IS NULL AND [ClientBranchId] IS NOT NULL)"
            ));

            // Add index for ClientBranchId
            entity.HasIndex(e => e.ClientBranchId);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure OrganizationRecord entity
        modelBuilder.Entity<OrganizationRecord>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Number).IsRequired().HasMaxLength(100);
            entity.Property(e => e.ImagePath).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            entity.HasOne(e => e.Organization)
                .WithMany(e => e.Records)
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure OrganizationLicense entity
        modelBuilder.Entity<OrganizationLicense>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Number).IsRequired().HasMaxLength(100);
            entity.Property(e => e.ImagePath).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            entity.HasOne(e => e.Organization)
                .WithMany(e => e.Licenses)
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure OrganizationWorker entity
        modelBuilder.Entity<OrganizationWorker>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(255);
            entity.Property(e => e.ResidenceNumber).IsRequired().HasMaxLength(50);
            entity.Property(e => e.ResidenceImagePath).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            entity.HasOne(e => e.Organization)
                .WithMany(e => e.Workers)
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure OrganizationCar entity
        modelBuilder.Entity<OrganizationCar>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.PlateNumber).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Color).IsRequired().HasMaxLength(50);
            entity.Property(e => e.SerialNumber).IsRequired().HasMaxLength(50);
            entity.Property(e => e.ImagePath).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            entity.HasOne(e => e.Organization)
                .WithMany(e => e.Cars)
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure Role entity
        modelBuilder.Entity<Role>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Description).HasMaxLength(255);

            // Index for Name (unique)
            entity.HasIndex(e => e.Name).IsUnique();

            // Seed default roles
            entity.HasData(
                new Role { Id = 1, Name = "Admin", Description = "Full system access" },
                new Role { Id = 2, Name = "User", Description = "Standard user access" }
            );
        });

        // Configure User entity
        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.FirebaseUid).IsRequired().HasMaxLength(128);
            entity.Property(e => e.Email).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Name).HasMaxLength(255);
            entity.Property(e => e.InitialAccountAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0m);
            entity.Property(e => e.CurrentAccountAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0m);
            entity.Property(e => e.ProfitPercentage).HasColumnType("decimal(5,2)").HasDefaultValue(0m);
            entity.Property(e => e.Salary).HasColumnType("decimal(18,2)").HasDefaultValue(0m);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Index for FirebaseUid (unique)
            entity.HasIndex(e => e.FirebaseUid).IsUnique();
            // Index for Email (unique)
            entity.HasIndex(e => e.Email).IsUnique();

            // Relationship to Role (required)
            entity.HasOne(e => e.Role)
                .WithMany(r => r.Users)
                .HasForeignKey(e => e.RoleId)
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired();

            // Optional relationship to Organization
            entity.HasOne(e => e.Organization)
                .WithMany()
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.SetNull)
                .IsRequired(false);
        });

        // Configure ExternalWorker entity
        modelBuilder.Entity<ExternalWorker>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(255);
            entity.Property(e => e.ResidenceNumber).IsRequired().HasMaxLength(50);
            entity.Property(e => e.ResidenceImagePath).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Relationship to Client (nullable)
            // Using NoAction to avoid cascade cycle: Client -> ClientBranch -> ExternalWorkers
            entity.HasOne(e => e.Client)
                .WithMany(e => e.ExternalWorkers)
                .HasForeignKey(e => e.ClientId)
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired(false);

            // Relationship to ClientBranch (nullable)
            entity.HasOne(e => e.ClientBranch)
                .WithMany(e => e.ExternalWorkers)
                .HasForeignKey(e => e.ClientBranchId)
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired(false);

            // CHECK constraint: must have either ClientId OR ClientBranchId (not both, not neither)
            entity.ToTable(t => t.HasCheckConstraint(
                "CK_ExternalWorker_Client_XOR_Branch",
                "([ClientId] IS NOT NULL AND [ClientBranchId] IS NULL) OR ([ClientId] IS NULL AND [ClientBranchId] IS NOT NULL)"
            ));

            // Indexes
            entity.HasIndex(e => e.ClientId);
            entity.HasIndex(e => e.ClientBranchId);
            entity.HasIndex(e => e.ResidenceNumber);
            entity.HasIndex(e => e.ExpiryDate);
            entity.HasIndex(e => e.WorkerType);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure OrganizationUsername entity
        modelBuilder.Entity<OrganizationUsername>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.SiteName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Username).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Password).IsRequired().HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            entity.HasOne(e => e.Organization)
                .WithMany(e => e.Usernames)
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);

            // Indexes
            entity.HasIndex(e => e.OrganizationId);
            entity.HasIndex(e => e.SiteName);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure ClientBranch entity
        modelBuilder.Entity<ClientBranch>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Email).HasMaxLength(255);
            entity.Property(e => e.PhoneNumber).HasMaxLength(20);
            entity.Property(e => e.Balance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.BranchType).HasMaxLength(100);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Relationship to parent Client
            entity.HasOne(e => e.ParentClient)
                .WithMany(e => e.ClientBranches)
                .HasForeignKey(e => e.ParentClientId)
                .OnDelete(DeleteBehavior.Cascade);

            // Indexes
            entity.HasIndex(e => e.ParentClientId);
            entity.HasIndex(e => e.Name);
            entity.HasIndex(e => e.Classification);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure UserPayment entity
        modelBuilder.Entity<UserPayment>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)").IsRequired();
            entity.Property(e => e.Description).IsRequired().HasMaxLength(500);
            entity.Property(e => e.Type).HasConversion<int>().HasDefaultValue(UserPaymentType.Payment);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Relationship to User
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            // Self-referencing optional link from a Profit entry to its parent Payment entry
            entity.HasOne(e => e.RelatedPayment)
                .WithMany()
                .HasForeignKey(e => e.RelatedPaymentId)
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired(false);

            // Indexes
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => e.Type);
            entity.HasIndex(e => e.RelatedPaymentId);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure ClientOperation entity
        modelBuilder.Entity<ClientOperation>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Notes).HasMaxLength(1000);
            entity.Property(e => e.Price).HasColumnType("decimal(18,2)");
            entity.Property(e => e.ExternalPersonName).HasMaxLength(255);
            entity.Property(e => e.ExternalPersonIdNumber).HasMaxLength(50);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // FK to Client (optional)
            entity.HasOne(e => e.Client)
                .WithMany()
                .HasForeignKey(e => e.ClientId)
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired(false);

            // FK to ClientBranch (optional)
            entity.HasOne(e => e.ClientBranch)
                .WithMany()
                .HasForeignKey(e => e.ClientBranchId)
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired(false);

            // FK to Organization (optional)
            entity.HasOne(e => e.Organization)
                .WithMany()
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired(false);

            // FK to User (performed by)
            entity.HasOne(e => e.PerformedByUser)
                .WithMany()
                .HasForeignKey(e => e.PerformedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            // Indexes
            entity.HasIndex(e => e.ClientId);
            entity.HasIndex(e => e.ClientBranchId);
            entity.HasIndex(e => e.OrganizationId);
            entity.HasIndex(e => e.Kind);
            entity.HasIndex(e => e.Type);
            entity.HasIndex(e => e.CreatedAt);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure Cost entity
        modelBuilder.Entity<Cost>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)").IsRequired();
            entity.Property(e => e.Description).IsRequired().HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Indexes
            entity.HasIndex(e => e.CostDate);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure ExternalEmployee entity
        modelBuilder.Entity<ExternalEmployee>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Salary).HasColumnType("decimal(18,2)").HasDefaultValue(0m);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Indexes
            entity.HasIndex(e => e.Name);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure EmployeeDeduction entity
        modelBuilder.Entity<EmployeeDeduction>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)").IsRequired();
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Optional FK to the system user the deduction belongs to
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired(false);

            // Optional FK to the external employee the deduction belongs to
            entity.HasOne(e => e.ExternalEmployee)
                .WithMany()
                .HasForeignKey(e => e.ExternalEmployeeId)
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired(false);

            // CHECK constraint: must belong to either a User OR an ExternalEmployee (not both, not neither)
            entity.ToTable(t => t.HasCheckConstraint(
                "CK_EmployeeDeduction_User_XOR_External",
                "([UserId] IS NOT NULL AND [ExternalEmployeeId] IS NULL) OR ([UserId] IS NULL AND [ExternalEmployeeId] IS NOT NULL)"
            ));

            // Indexes
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.ExternalEmployeeId);
            entity.HasIndex(e => e.DeductionDate);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure EmployeeLoan entity — same shape as EmployeeDeduction, separate table
        modelBuilder.Entity<EmployeeLoan>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)").IsRequired();
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Optional FK to the system user the loan belongs to
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired(false);

            // Optional FK to the external employee the loan belongs to
            entity.HasOne(e => e.ExternalEmployee)
                .WithMany()
                .HasForeignKey(e => e.ExternalEmployeeId)
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired(false);

            // CHECK constraint: must belong to either a User OR an ExternalEmployee (not both, not neither)
            entity.ToTable(t => t.HasCheckConstraint(
                "CK_EmployeeLoan_User_XOR_External",
                "([UserId] IS NOT NULL AND [ExternalEmployeeId] IS NULL) OR ([UserId] IS NULL AND [ExternalEmployeeId] IS NOT NULL)"
            ));

            // Indexes
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.ExternalEmployeeId);
            entity.HasIndex(e => e.LoanDate);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure EmployeeSalaryPayment entity — same ownership shape as EmployeeLoan,
        // but attributed to an explicit salary month (Year/Month) rather than its date.
        modelBuilder.Entity<EmployeeSalaryPayment>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)").IsRequired();
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Optional FK to the system user the payment belongs to
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired(false);

            // Optional FK to the external employee the payment belongs to
            entity.HasOne(e => e.ExternalEmployee)
                .WithMany()
                .HasForeignKey(e => e.ExternalEmployeeId)
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired(false);

            // CHECK constraint: must belong to either a User OR an ExternalEmployee (not both, not neither)
            entity.ToTable(t => t.HasCheckConstraint(
                "CK_EmployeeSalaryPayment_User_XOR_External",
                "([UserId] IS NOT NULL AND [ExternalEmployeeId] IS NULL) OR ([UserId] IS NULL AND [ExternalEmployeeId] IS NOT NULL)"
            ));

            // Indexes
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.ExternalEmployeeId);
            entity.HasIndex(e => new { e.Year, e.Month });

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure Rent entity
        modelBuilder.Entity<Rent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.AssetName).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Notes).HasMaxLength(1000);
            entity.Property(e => e.MonthlyAmount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.ExternalPersonName).HasMaxLength(255);
            entity.Property(e => e.ExternalPersonIdNumber).HasMaxLength(50);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Optional FKs to the three possible renters. NoAction mirrors ClientOperation —
            // it avoids the Client -> ClientBranch -> Rent cascade cycle.
            entity.HasOne(e => e.Client)
                .WithMany()
                .HasForeignKey(e => e.ClientId)
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired(false);

            entity.HasOne(e => e.ClientBranch)
                .WithMany()
                .HasForeignKey(e => e.ClientBranchId)
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired(false);

            entity.HasOne(e => e.Organization)
                .WithMany()
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired(false);

            // Indexes
            entity.HasIndex(e => e.ClientId);
            entity.HasIndex(e => e.ClientBranchId);
            entity.HasIndex(e => e.OrganizationId);
            entity.HasIndex(e => e.TargetType);
            entity.HasIndex(e => e.IsActive);
            entity.HasIndex(e => e.AssetName);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure RentCharge entity
        modelBuilder.Entity<RentCharge>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)").IsRequired();
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            entity.HasOne(e => e.Rent)
                .WithMany(r => r.Charges)
                .HasForeignKey(e => e.RentId)
                .OnDelete(DeleteBehavior.Cascade);

            // One due per rent per month. Filtered so soft-deleted rows don't block a re-add.
            entity.HasIndex(e => new { e.RentId, e.Year, e.Month })
                .IsUnique()
                .HasFilter("[IsDeleted] = 0");
            entity.HasIndex(e => new { e.Year, e.Month });

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure RentPayment entity
        modelBuilder.Entity<RentPayment>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)").IsRequired();
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            entity.HasOne(e => e.Rent)
                .WithMany(r => r.Payments)
                .HasForeignKey(e => e.RentId)
                .OnDelete(DeleteBehavior.Cascade);

            // Indexes
            entity.HasIndex(e => e.RentId);
            entity.HasIndex(e => e.PaymentDate);

            // Global query filter for soft delete
            entity.HasQueryFilter(e => !e.IsDeleted);
        });

        // Configure UserPagePermission entity
        modelBuilder.Entity<UserPagePermission>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.PageKey).IsRequired().HasMaxLength(50);
            entity.Property(e => e.UpdatedAt).HasDefaultValueSql("GETUTCDATE()");

            // Permissions die with their user
            entity.HasOne(e => e.User)
                .WithMany(u => u.PagePermissions)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // One row per user per page
            entity.HasIndex(e => new { e.UserId, e.PageKey }).IsUnique();
        });
    }

    public override int SaveChanges()
    {
        UpdateTimestamps();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        UpdateTimestamps();
        return base.SaveChangesAsync(cancellationToken);
    }

    private void UpdateTimestamps()
    {
        var entries = ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added || e.State == EntityState.Modified);

        foreach (var entry in entries)
        {
            if (entry.Entity is Client client)
            {
                if (entry.State == EntityState.Added)
                    client.CreatedAt = DateTime.UtcNow;
                client.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is Organization organization)
            {
                if (entry.State == EntityState.Added)
                    organization.CreatedAt = DateTime.UtcNow;
                organization.UpdatedAt = DateTime.UtcNow;
            }
            // Add similar logic for other entities that have timestamps
            else if (entry.Entity is OrganizationRecord record)
            {
                if (entry.State == EntityState.Added)
                    record.CreatedAt = DateTime.UtcNow;
                record.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is OrganizationLicense license)
            {
                if (entry.State == EntityState.Added)
                    license.CreatedAt = DateTime.UtcNow;
                license.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is OrganizationWorker worker)
            {
                if (entry.State == EntityState.Added)
                    worker.CreatedAt = DateTime.UtcNow;
                worker.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is OrganizationCar car)
            {
                if (entry.State == EntityState.Added)
                    car.CreatedAt = DateTime.UtcNow;
                car.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is User user)
            {
                if (entry.State == EntityState.Added)
                    user.CreatedAt = DateTime.UtcNow;
                user.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is ExternalWorker externalWorker)
            {
                if (entry.State == EntityState.Added)
                    externalWorker.CreatedAt = DateTime.UtcNow;
                externalWorker.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is OrganizationUsername username)
            {
                if (entry.State == EntityState.Added)
                    username.CreatedAt = DateTime.UtcNow;
                username.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is ClientBranch branch)
            {
                if (entry.State == EntityState.Added)
                    branch.CreatedAt = DateTime.UtcNow;
                branch.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is UserPayment payment)
            {
                if (entry.State == EntityState.Added)
                    payment.CreatedAt = DateTime.UtcNow;
                payment.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is ClientOperation operation)
            {
                if (entry.State == EntityState.Added)
                    operation.CreatedAt = DateTime.UtcNow;
                operation.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is ExternalEmployee externalEmployee)
            {
                if (entry.State == EntityState.Added)
                    externalEmployee.CreatedAt = DateTime.UtcNow;
                externalEmployee.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is EmployeeDeduction deduction)
            {
                if (entry.State == EntityState.Added)
                    deduction.CreatedAt = DateTime.UtcNow;
                deduction.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is EmployeeLoan loan)
            {
                if (entry.State == EntityState.Added)
                    loan.CreatedAt = DateTime.UtcNow;
                loan.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is Rent rent)
            {
                if (entry.State == EntityState.Added)
                    rent.CreatedAt = DateTime.UtcNow;
                rent.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is RentCharge rentCharge)
            {
                if (entry.State == EntityState.Added)
                    rentCharge.CreatedAt = DateTime.UtcNow;
                rentCharge.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is RentPayment rentPayment)
            {
                if (entry.State == EntityState.Added)
                    rentPayment.CreatedAt = DateTime.UtcNow;
                rentPayment.UpdatedAt = DateTime.UtcNow;
            }
            else if (entry.Entity is UserPagePermission pagePermission)
            {
                pagePermission.UpdatedAt = DateTime.UtcNow;
            }
        }
    }
}