using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Catalog;
using Seatline.Api.Demo;
using Seatline.Api.Door;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<Movie> Movies => Set<Movie>();

    public DbSet<Auditorium> Auditoriums => Set<Auditorium>();

    public DbSet<Seat> Seats => Set<Seat>();

    public DbSet<Screening> Screenings => Set<Screening>();

    public DbSet<SeatReservation> SeatReservations => Set<SeatReservation>();

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OrderSeat> OrderSeats => Set<OrderSeat>();

    public DbSet<Ticket> Tickets => Set<Ticket>();

    public DbSet<OfflineConflict> OfflineConflicts => Set<OfflineConflict>();

    public DbSet<TicketType> TicketTypes => Set<TicketType>();

    public DbSet<Coupon> Coupons => Set<Coupon>();

    public DbSet<OutgoingEmail> OutgoingEmails => Set<OutgoingEmail>();

    public DbSet<Refund> Refunds => Set<Refund>();

    public DbSet<ActivityEntry> ActivityEntries => Set<ActivityEntry>();

    public DbSet<DemoState> DemoStates => Set<DemoState>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.HasPostgresExtension("btree_gist");

        builder.Entity<AppUser>(user =>
        {
            user.Property(u => u.DisplayName).HasMaxLength(80).IsRequired();
            user.Property(u => u.SessionVersion).HasDefaultValue(0);
        });

        builder.Entity<RefreshToken>(token =>
        {
            token.ToTable("RefreshTokens");
            token.HasKey(t => t.Id);
            token.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
            token.Property(t => t.ReplacedByTokenHash).HasMaxLength(64);
            token.HasIndex(t => t.TokenHash).IsUnique();
            token.HasOne(t => t.User)
                .WithMany(u => u.RefreshTokens)
                .HasForeignKey(t => t.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        ConfigureCatalog(builder);
        ConfigureReservations(builder);
        ConfigurePricing(builder);
        ConfigureOrders(builder);
        ConfigureRefunds(builder);
        ConfigureTickets(builder);
        ConfigureOfflineConflicts(builder);
        ConfigureOutbox(builder);
        ConfigureActivity(builder);
        ConfigureDemo(builder);
    }

    private static void ConfigureDemo(ModelBuilder builder)
    {
        builder.Entity<DemoState>(state =>
        {
            state.ToTable("DemoState", t => t.HasCheckConstraint(
                "CK_DemoState_single_row", $"\"Id\" = {DemoState.SingleId}"));
            state.HasKey(s => s.Id);
            state.Property(s => s.Id).ValueGeneratedNever();
        });
    }

    private static void ConfigureActivity(ModelBuilder builder)
    {
        builder.Entity<ActivityEntry>(entry =>
        {
            entry.ToTable("ActivityEntries");
            entry.HasKey(e => e.Id);
            entry.Property(e => e.ActorName).HasMaxLength(80).IsRequired();
            entry.Property(e => e.Action).HasMaxLength(40).IsRequired();
            entry.Property(e => e.SubjectLabel).HasMaxLength(200).IsRequired();
            entry.Property(e => e.Data).HasColumnType("jsonb").IsRequired();
            entry.HasIndex(e => e.At);
            entry.HasIndex(e => new { e.ActorId, e.At });
        });
    }

    private static void ConfigurePricing(ModelBuilder builder)
    {
        builder.Entity<TicketType>(type =>
        {
            type.ToTable("TicketTypes");
            type.HasKey(t => t.Id);
            type.Property(t => t.Name).HasMaxLength(40).IsRequired();
            type.Property(t => t.NameEs).HasMaxLength(40).IsRequired();
            type.HasData(DefaultTicketTypes.All());
        });

        builder.Entity<Coupon>(coupon =>
        {
            coupon.ToTable("Coupons");
            coupon.HasKey(c => c.Id);
            coupon.Property(c => c.Code).HasMaxLength(20).IsRequired();
            coupon.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16);
            coupon.Property(c => c.Value).HasColumnType("numeric(10,2)");
            coupon.HasIndex(c => c.Code).IsUnique();
        });
    }

    private static void ConfigureRefunds(ModelBuilder builder)
    {
        builder.Entity<Refund>(refund =>
        {
            refund.ToTable("Refunds");
            refund.HasKey(r => r.Id);
            refund.Property(r => r.Amount).HasColumnType("numeric(8,2)");
            refund.Property(r => r.Reason).HasMaxLength(32).IsRequired();
            refund.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
            refund.Property(r => r.IdempotencyKey).HasMaxLength(64).IsRequired();
            refund.HasIndex(r => r.IdempotencyKey).IsUnique();
            refund.HasIndex(r => r.OrderId);

            // The sweeper's query: records still waiting for the gateway.
            refund.HasIndex(r => r.Status).HasFilter($"\"Status\" = '{nameof(RefundStatus.Pending)}'");
            refund.HasOne<Order>()
                .WithMany()
                .HasForeignKey(r => r.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureTickets(ModelBuilder builder)
    {
        builder.Entity<Ticket>(ticket =>
        {
            ticket.ToTable("Tickets");
            ticket.HasKey(t => t.Id);
            ticket.Property(t => t.Row).HasMaxLength(1).IsRequired();
            ticket.Property(t => t.Status).HasConversion<string>().HasMaxLength(16);
            ticket.Property(t => t.PaidPrice).HasColumnType("numeric(10,2)");
            ticket.Property(t => t.UsedReportedBy).HasMaxLength(100);
            ticket.HasOne<TicketType>()
                .WithMany()
                .HasForeignKey(t => t.TicketTypeId)
                .OnDelete(DeleteBehavior.Restrict);

            // Like seat reservations, the database refuses a second live ticket for a seat of a screening. Cancelled
            // tickets ("no email, no charge") are left out, so a seat put back on sale can be sold and ticketed again.
            ticket.HasIndex(t => new { t.ScreeningId, t.SeatId })
                .IsUnique()
                .HasFilter($"\"Status\" <> '{nameof(TicketStatus.Cancelled)}'");
            ticket.HasIndex(t => t.OrderId);
            ticket.HasIndex(t => t.RefundId);
            ticket.HasOne<Order>()
                .WithMany()
                .HasForeignKey(t => t.OrderId)
                .OnDelete(DeleteBehavior.Cascade);

            // NoAction is checked at the end of the statement, so deleting an order (which cascades to both its
            // tickets and its refunds) still works.
            ticket.HasOne<Refund>()
                .WithMany()
                .HasForeignKey(t => t.RefundId)
                .OnDelete(DeleteBehavior.NoAction);
        });
    }

    private static void ConfigureOfflineConflicts(ModelBuilder builder)
    {
        builder.Entity<OfflineConflict>(conflict =>
        {
            conflict.ToTable("OfflineConflicts", t => t.HasCheckConstraint(
                "CK_OfflineConflicts_kind",
                $"\"Kind\" IN ('{OfflineConflictKinds.Repeated}', '{OfflineConflictKinds.Cancelled}')"));
            conflict.HasKey(c => c.Id);
            conflict.Property(c => c.Id).ValueGeneratedNever();
            conflict.Property(c => c.Kind).HasMaxLength(16).IsRequired();
            conflict.Property(c => c.ScannedBy).HasMaxLength(100).IsRequired();

            // The only foreign key: a conflict goes with its ticket, and none can be written for a ticket that a demo
            // reset has just erased. The screening and the account are plain ids, as in the ticket itself.
            conflict.HasOne<Ticket>()
                .WithMany()
                .HasForeignKey(c => c.TicketId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureOutbox(ModelBuilder builder)
    {
        builder.Entity<OutgoingEmail>(email =>
        {
            email.ToTable("OutgoingEmails");
            email.HasKey(e => e.Id);
            email.Property(e => e.To).HasMaxLength(256).IsRequired();
            email.Property(e => e.Subject).HasMaxLength(500);
            email.Property(e => e.Language).HasMaxLength(2).IsRequired();
            email.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            email.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16)
                .HasDefaultValue(OutgoingEmailKind.Confirmation);
            email.Property(e => e.LastError).HasMaxLength(2000);

            // One confirmation per order and one cancellation per refund; NULLS NOT DISTINCT keeps it to one
            // confirmation (no refund). Time-change notices are outside the index: an order may have several.
            email.HasIndex(e => new { e.OrderId, e.Kind, e.RefundId })
                .IsUnique()
                .AreNullsDistinct(false)
                .HasFilter("\"Kind\" IN ('Confirmation', 'Cancellation')");
            email.HasIndex(e => e.RefundId);

            // The sender's claim query: due Pending rows.
            email.HasIndex(e => e.NextAttemptAt).HasFilter("\"Status\" = 'Pending'");
            email.HasOne<Order>()
                .WithMany()
                .HasForeignKey(e => e.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            email.HasOne<Refund>()
                .WithMany()
                .HasForeignKey(e => e.RefundId)
                .OnDelete(DeleteBehavior.NoAction);
        });
    }

    private static void ConfigureOrders(ModelBuilder builder)
    {
        builder.Entity<Order>(order =>
        {
            order.ToTable("Orders");
            order.HasKey(o => o.Id);
            order.Property(o => o.Amount).HasColumnType("numeric(8,2)");
            order.Property(o => o.Discount).HasColumnType("numeric(10,2)");
            order.Property(o => o.Status).HasConversion<string>().HasMaxLength(16);
            order.Property(o => o.Provider).HasMaxLength(16).IsRequired();
            order.Property(o => o.ProviderSessionId).HasMaxLength(255);
            order.Property(o => o.PaymentUrl).HasMaxLength(2048);
            order.Property(o => o.ProviderPaymentId).HasMaxLength(255);
            order.Property(o => o.RefundReason).HasMaxLength(32);
            order.Property(o => o.Language).HasMaxLength(2).IsRequired().HasDefaultValue(OrderLanguages.English);
            order.Property(o => o.PaymentMethod).HasMaxLength(16);
            order.Property(o => o.CustomerEmail).HasMaxLength(256);
            order.ToTable(t =>
            {
                // A counter order is sold by a named seller for a known method; every other order has a customer.
                t.HasCheckConstraint(
                    "CK_Orders_counter_seller_and_method",
                    "\"Provider\" <> 'counter' OR (\"SoldById\" IS NOT NULL AND \"PaymentMethod\" IS NOT NULL AND \"PaymentMethod\" IN ('cash', 'card'))");
                t.HasCheckConstraint(
                    "CK_Orders_online_has_customer",
                    "\"Provider\" = 'counter' OR \"UserId\" IS NOT NULL");
            });
            order.HasIndex(o => o.ProviderSessionId).IsUnique().HasFilter("\"ProviderSessionId\" IS NOT NULL");
            order.HasIndex(o => o.HoldId);
            order.HasIndex(o => new { o.CouponId, o.Status });
            order.HasOne<Coupon>()
                .WithMany()
                .HasForeignKey(o => o.CouponId)
                .OnDelete(DeleteBehavior.Restrict);
            order.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(o => o.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            order.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(o => o.SoldById)
                .OnDelete(DeleteBehavior.Restrict);
            order.HasOne<Screening>()
                .WithMany()
                .HasForeignKey(o => o.ScreeningId)
                .OnDelete(DeleteBehavior.Restrict);
            order.HasMany(o => o.Seats)
                .WithOne()
                .HasForeignKey(s => s.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<OrderSeat>(seat =>
        {
            seat.ToTable("OrderSeats");
            seat.HasKey(s => new { s.OrderId, s.SeatId });
            seat.Property(s => s.Row).HasMaxLength(1).IsRequired();
            seat.Property(s => s.ListPrice).HasColumnType("numeric(10,2)");
            seat.Property(s => s.PaidPrice).HasColumnType("numeric(10,2)");
            seat.HasOne<TicketType>()
                .WithMany()
                .HasForeignKey(s => s.TicketTypeId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureCatalog(ModelBuilder builder)
    {
        builder.Entity<Movie>(movie =>
        {
            movie.ToTable("Movies");
            movie.HasKey(m => m.Id);
            movie.Property(m => m.Title).HasMaxLength(200).IsRequired();
            movie.Property(m => m.Synopsis).HasMaxLength(2000).IsRequired();
            movie.Property(m => m.TitleEs).HasMaxLength(200);
            movie.Property(m => m.SynopsisEs).HasMaxLength(2000);
            movie.Property(m => m.AgeRating).HasMaxLength(16).IsRequired();
            movie.Property(m => m.PosterUrl).HasMaxLength(500);
        });

        builder.Entity<Auditorium>(auditorium =>
        {
            auditorium.ToTable("Auditoriums");
            auditorium.HasKey(a => a.Id);
            auditorium.Property(a => a.Name).HasMaxLength(80).IsRequired();
            auditorium.HasMany(a => a.Seats)
                .WithOne()
                .HasForeignKey(s => s.AuditoriumId)
                .OnDelete(DeleteBehavior.Cascade);
            auditorium.HasData(new Auditorium
            {
                Id = HallLayout.AuditoriumId,
                Name = HallLayout.Name,
                Lines = HallLayout.Plan.Lines,
                Columns = HallLayout.Plan.Columns,
                Capacity = HallLayout.Plan.Capacity,
                Active = true,
            });
        });

        builder.Entity<Seat>(seat =>
        {
            seat.ToTable("Seats");
            seat.HasKey(s => s.Id);
            seat.Property(s => s.Row).HasMaxLength(1).IsRequired();
            seat.Property(s => s.Kind).HasConversion<string>().HasMaxLength(16);
            seat.HasIndex(s => new { s.AuditoriumId, s.Row, s.Number }).IsUnique();
            seat.HasIndex(s => new { s.AuditoriumId, s.Line, s.Column }).IsUnique();
            seat.HasData(HallLayout.Seats());
        });

        builder.Entity<Screening>(screening =>
        {
            screening.ToTable("Screenings");
            screening.HasKey(s => s.Id);
            screening.Property(s => s.Price).HasColumnType("numeric(6,2)");
            screening.Property(s => s.Status).HasConversion<string>().HasMaxLength(16);
            screening.HasOne(s => s.Movie)
                .WithMany()
                .HasForeignKey(s => s.MovieId)
                .OnDelete(DeleteBehavior.Restrict);
            screening.HasOne<Auditorium>()
                .WithMany()
                .HasForeignKey(s => s.AuditoriumId)
                .OnDelete(DeleteBehavior.Restrict);
            screening.HasIndex(s => new { s.AuditoriumId, s.StartsAt });
        });
    }

    private static void ConfigureReservations(ModelBuilder builder)
    {
        builder.Entity<SeatReservation>(reservation =>
        {
            reservation.ToTable("SeatReservations");
            reservation.HasKey(r => r.Id);
            reservation.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
            reservation.HasIndex(r => new { r.ScreeningId, r.SeatId }).IsUnique();
            reservation.HasIndex(r => r.HoldId);
            reservation.HasIndex(r => r.ExpiresAt);
            reservation.HasOne<Screening>()
                .WithMany()
                .HasForeignKey(r => r.ScreeningId)
                .OnDelete(DeleteBehavior.Cascade);
            reservation.HasOne(r => r.Seat)
                .WithMany()
                .HasForeignKey(r => r.SeatId)
                .OnDelete(DeleteBehavior.Restrict);
            reservation.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
