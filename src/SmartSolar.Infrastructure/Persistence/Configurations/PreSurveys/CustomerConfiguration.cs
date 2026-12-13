using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartSolar.Modules.PreSurvey.Entities;

namespace SmartSolar.Infrastructure.Persistence.Configurations.PreSurveys;

public sealed class CustomerConfiguration
    : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("customer");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasColumnName("id");

        builder.Property(x => x.UserId)
            .HasColumnName("user_id")
            .IsRequired();


        // The principal key of the customer FKs (CustomerDomainForeignKeyNormalization): the former unique index IX_customer_user_id, now a unique
        // constraint of the same name backed by the same index (one customer row per user, as before).
        builder.HasAlternateKey(x => x.UserId)
            .HasName(SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog.CustomerUserKey);

        // 2026-12-14 (B2C): customer_type, company_name and tax_code are no longer mapped (individual customers only); they are dropped by the
        // reviewable migration RemoveCorporateCustomerFields.


        builder.Property(x => x.Note)
            .HasColumnName("note")
            .IsRequired(false);

        builder.HasOne(x => x.User)
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}