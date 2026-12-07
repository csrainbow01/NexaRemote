using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace NexaRemote.Server;

public sealed class RemoteDbContext(DbContextOptions<RemoteDbContext> options)
    : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<RemoteDevice> Devices => Set<RemoteDevice>();

    public DbSet<RemoteSession> Sessions => Set<RemoteSession>();

    public DbSet<TrustedControllerGrant> TrustedControllerGrants => Set<TrustedControllerGrant>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<RemoteDevice>()
            .HasIndex(device => new { device.UserId, device.Fingerprint })
            .IsUnique();
        builder.Entity<RemoteDevice>()
            .HasIndex(device => device.SupportId)
            .IsUnique();
        builder.Entity<RemoteDevice>()
            .HasOne<IdentityUser>()
            .WithMany()
            .HasForeignKey(device => device.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Entity<RemoteSession>()
            .HasOne(session => session.HostDevice)
            .WithMany()
            .HasForeignKey(session => session.HostDeviceId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<RemoteSession>()
            .HasOne(session => session.ControllerDevice)
            .WithMany()
            .HasForeignKey(session => session.ControllerDeviceId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<RemoteSession>()
            .Property(session => session.Status)
            .HasConversion<string>();
        builder.Entity<RemoteSession>()
            .HasIndex(session => new { session.HostDeviceId, session.Status, session.ExpiresAtUnixMs });
        builder.Entity<TrustedControllerGrant>()
            .HasOne<RemoteDevice>()
            .WithMany()
            .HasForeignKey(grant => grant.HostDeviceId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Entity<TrustedControllerGrant>()
            .HasOne<RemoteDevice>()
            .WithMany()
            .HasForeignKey(grant => grant.ControllerDeviceId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Entity<TrustedControllerGrant>()
            .HasIndex(grant => new { grant.HostDeviceId, grant.ControllerDeviceId })
            .IsUnique();
    }
}
