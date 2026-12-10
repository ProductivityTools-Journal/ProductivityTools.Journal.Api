using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProductivityTools.Meetings.Database.Objects;
using System.Data;
using System.Security.Cryptography.X509Certificates;

namespace ProductivityTools.Meetings.Database
{
    public class MeetingContext : DbContext
    {
        private readonly IConfiguration configuration;

        public MeetingContext(IConfiguration configuration)
        {
            this.configuration = configuration;
        }

        public DbSet<Page> Pages { get; set; }
        //public DbSet<JournalItemNotes> JournalItemNotes { get; set; }
        public DbSet<Objects.Journal> Journal { get; set; }
        public DbSet<JournalOwner> JournalOwner { get; set; }
        public DbSet<PageTaskLink> PageTaskLinks { get; set; }
        public DbSet<OAuthSigningKey> OAuthSigningKeys { get; set; }
        public DbSet<OAuthClient> OAuthClients { get; set; }
        public DbSet<OAuthAuthorizationCode> OAuthAuthorizationCodes { get; set; }
        public DbSet<OAuthRefreshToken> OAuthRefreshTokens { get; set; }


        private static readonly ILoggerFactory DbLoggerFactory = LoggerFactory.Create(builder =>
        {
            builder.AddConsole()
                   .AddFilter(DbLoggerCategory.Database.Command.Name, LogLevel.Information);
        });

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            if (!optionsBuilder.IsConfigured)
            {
                optionsBuilder.UseSqlServer(configuration.GetConnectionString("PTJournal"));
                optionsBuilder.UseLoggerFactory(DbLoggerFactory);
                optionsBuilder.EnableSensitiveDataLogging();
                base.OnConfiguring(optionsBuilder);
            }
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasDefaultSchema("j");
            modelBuilder.Entity<Page>().ToTable("Page");
            modelBuilder.Entity<Page>().HasKey(x => x.PageId);
            //modelBuilder.Entity<JournalItemNotes>().HasKey(x => x.JournalItemNotesId);
            //modelBuilder.Entity<JournalItemNotes>().Ignore(x=>x.Status);

            modelBuilder.Entity<ProductivityTools.Meetings.Database.Objects.Journal>()
                .ToTable("Journal", "j").HasKey(x => x.JournalId);
            modelBuilder.Entity<ProductivityTools.Meetings.Database.Objects.Journal>().Property(x => x.ParentId).IsRequired(false);


            modelBuilder.Entity<JournalOwner>().HasKey("JournalId", "UserId");
            // modelBuilder.Entity<Tree>().HasOne(x => x.Parent).WithMany(x => x.Parent);

            modelBuilder.Entity<PageTaskLink>()
                .ToTable("PageTaskLink", "j")
                .HasKey(x => x.PageTaskLinkId);
            modelBuilder.Entity<PageTaskLink>()
                .HasIndex(x => x.ClientTaskId)
                .IsUnique();
            modelBuilder.Entity<PageTaskLink>()
                .HasIndex(x => x.PageId);

            modelBuilder.Entity<OAuthSigningKey>()
                .ToTable("OAuthSigningKey", "j")
                .HasKey(x => x.KeyId);

            modelBuilder.Entity<OAuthClient>()
                .ToTable("OAuthClient", "j")
                .HasKey(x => x.ClientId);

            modelBuilder.Entity<OAuthAuthorizationCode>()
                .ToTable("OAuthAuthorizationCode", "j")
                .HasKey(x => x.CodeHash);

            modelBuilder.Entity<OAuthRefreshToken>()
                .ToTable("OAuthRefreshToken", "j")
                .HasKey(x => x.TokenHash);

            base.OnModelCreating(modelBuilder);
        }


    }
}
