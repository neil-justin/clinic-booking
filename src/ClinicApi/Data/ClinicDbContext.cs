using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Data;

/// <summary>Shared EF model for the writer and the read-only slot-search connection.</summary>
public abstract class ClinicContextBase<TContext>(DbContextOptions<TContext> options)
    : DbContext(options) where TContext : DbContext
{
    public DbSet<Patient> Patients => Set<Patient>();
    public DbSet<Doctor> Doctors => Set<Doctor>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<Slot> Slots => Set<Slot>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<ArchivedBooking> BookingsArchive => Set<ArchivedBooking>();
    public DbSet<BookingArchiveJob> BookingArchiveJobs => Set<BookingArchiveJob>();
    public DbSet<WaitlistEntry> Waitlist => Set<WaitlistEntry>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<ClinicDocument> ClinicDocuments => Set<ClinicDocument>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<OutboxDeadLetter> OutboxDeadLetters => Set<OutboxDeadLetter>();
    public DbSet<ClinicUser> Users => Set<ClinicUser>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<BookingEvent> BookingEvents => Set<BookingEvent>();
    public DbSet<AssistantDailyUsage> AssistantDailyUsage => Set<AssistantDailyUsage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.Entity<ClinicDocument>()
            .Property(document => document.Embedding)
            .HasColumnType($"vector({ClinicDocument.EmbeddingDimensions})");

        modelBuilder.Entity<Slot>()
            .HasOne<Doctor>().WithMany().HasForeignKey(slot => slot.DoctorId);
        modelBuilder.Entity<Slot>()
            .HasIndex(slot => slot.StartsAtUtc)
            .HasDatabaseName("IX_Slots_Available_StartsAtUtc")
            .HasFilter("NOT \"IsBooked\"");
        modelBuilder.Entity<Slot>()
            .HasIndex(slot => new { slot.DoctorId, slot.StartsAtUtc })
            .HasDatabaseName("IX_Slots_Available_DoctorId_StartsAtUtc")
            .HasFilter("NOT \"IsBooked\"");

        modelBuilder.Entity<Booking>().HasKey(booking => new { booking.Id, booking.SlotStartsAtUtc });
        modelBuilder.Entity<Booking>()
            .HasOne<Slot>().WithMany().HasForeignKey(booking => booking.SlotId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Booking>()
            .HasOne<Patient>().WithMany().HasForeignKey(booking => booking.PatientId);
        modelBuilder.Entity<Booking>()
            .HasIndex(booking => new { booking.SlotId, booking.SlotStartsAtUtc })
            .HasDatabaseName("IX_Bookings_SlotId")
            .IsUnique();
        modelBuilder.Entity<Booking>()
            .Property(booking => booking.Version).HasDefaultValue(1L).IsConcurrencyToken();

        modelBuilder.Entity<BookingEvent>()
            .HasIndex(entry => new { entry.PatientId, entry.Kind, entry.OccurredAtUtc })
            .HasDatabaseName("IX_BookingEvents_PatientId_Kind_OccurredAtUtc");
        modelBuilder.Entity<BookingEvent>()
            .HasIndex(entry => entry.OccurredAtUtc)
            .HasDatabaseName("IX_BookingEvents_OccurredAtUtc");

        modelBuilder.Entity<ArchivedBooking>().ToTable("BookingsArchive");
        modelBuilder.Entity<ArchivedBooking>().HasKey(booking => booking.Id);
        modelBuilder.Entity<BookingArchiveJob>().ToTable("BookingArchiveJobs");
        modelBuilder.Entity<BookingArchiveJob>().HasKey(job => job.Id);
        modelBuilder.Entity<BookingArchiveJob>()
            .HasIndex(job => job.MonthStartUtc)
            .HasDatabaseName("UX_BookingArchiveJobs_MonthStartUtc")
            .IsUnique();

        modelBuilder.Entity<WaitlistEntry>()
            .HasOne<Patient>().WithMany().HasForeignKey(entry => entry.PatientId);
        modelBuilder.Entity<WaitlistEntry>()
            .HasOne<Doctor>().WithMany().HasForeignKey(entry => entry.DoctorId);

        modelBuilder.Entity<IdempotencyRecord>().HasIndex(record => record.Key).IsUnique();
        modelBuilder.Entity<OutboxMessage>().HasIndex(message => message.ProcessedAtUtc);
        modelBuilder.HasSequence<long>("OutboxFencingTokenSequence");

        modelBuilder.Entity<ClinicUser>()
            .HasIndex(user => user.Email).IsUnique();
        modelBuilder.Entity<ClinicUser>()
            .Property(user => user.TokenVersion).HasDefaultValue(1L);
        modelBuilder.Entity<ClinicUser>()
            .HasOne<Patient>().WithMany().HasForeignKey(user => user.PatientId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<AuditLog>().HasIndex(entry => entry.OccurredAtUtc);
        modelBuilder.Entity<AuditLog>().HasIndex(entry => entry.PatientId);

        modelBuilder.Entity<AssistantDailyUsage>().HasKey(usage => new { usage.Caller, usage.DayUtc });
    }
}

public sealed class ClinicDbContext(DbContextOptions<ClinicDbContext> options)
    : ClinicContextBase<ClinicDbContext>(options);
