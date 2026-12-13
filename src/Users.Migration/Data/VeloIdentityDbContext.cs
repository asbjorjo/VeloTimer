using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using System;
using System.Threading.Tasks;
using VeloTime.Users.Migration.Models.Identity;
using VeloTime.Users.Migration.Util;

namespace VeloTime.Users.Migration.Data
{
    public class VeloIdentityDbContext : IdentityDbContext<User, Role, Guid>, IDataProtectionKeyContext

    {
        public VeloIdentityDbContext(DbContextOptions<VeloIdentityDbContext> options) : base(options)
        {
        }

        public DbSet<DataProtectionKey> DataProtectionKeys { get; set; }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            builder.HasDefaultSchema("identity");

            base.OnModelCreating(builder);

            builder.Entity<User>()
                .ToTable("users");
            builder.Entity<Role>()
                .ToTable("roles");
            builder.Entity<IdentityRoleClaim<Guid>>()
                .ToTable("role_claims");
            builder.Entity<IdentityUserClaim<Guid>>()
                .ToTable("user_claims");
            builder.Entity<IdentityUserLogin<Guid>>()
                .ToTable("user_logins");
            builder.Entity<IdentityUserToken<Guid>>()
                .ToTable("user_tokens");
            builder.Entity<IdentityUserRole<Guid>>()
                .ToTable("userroles");
            builder.Entity<DataProtectionKey>()
                .ToTable("dataprotection_keys");

            builder.SnakeCaseModel();

            //builder.Entity<Role>()
            //    .HasData(
            //        new Role { Id = Guid.NewGuid(), Name = "User", NormalizedName = "USER " },
            //        new Role { Id = Guid.NewGuid(), Name = "Admin", NormalizedName = "ADMIN" }
            //    );
        }
    }
}
