using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Poliedro.Billing.Domain.Billing;

namespace Poliedro.Billing.Infraestructure.Persistence.Mysql.EntityFramework.EntityConfigurations;

public sealed class BillingEmissionStateConfiguration : IEntityTypeConfiguration<BillingEmissionState>
{
    public void Configure(EntityTypeBuilder<BillingEmissionState> builder)
    {
        builder.ToTable("billing_emission_state").HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(64).IsRequired();
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.CompanyProviderId).HasColumnName("company_provider_id");
        builder.Property(x => x.ProviderId).HasColumnName("provider_id");
        builder.Property(x => x.ResolutionId).HasColumnName("resolution_id");
        builder.Property(x => x.DocumentType).HasColumnName("document_type").HasMaxLength(20).IsRequired();
        builder.Property(x => x.Prefix).HasColumnName("prefix").HasMaxLength(30).IsRequired();
        builder.Property(x => x.ClientNumber).HasColumnName("client_number").HasMaxLength(100).IsRequired();
        builder.Property(x => x.RequestHash).HasColumnName("request_hash").HasMaxLength(64).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).HasConversion<string>().IsRequired();
        builder.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        builder.Property(x => x.Consecutive).HasColumnName("consecutive").HasMaxLength(50);
        builder.Property(x => x.DocumentKey).HasColumnName("document_key").HasMaxLength(200);
        builder.Property(x => x.QrCode).HasColumnName("qr_code").HasColumnType("text");
        builder.Property(x => x.ProviderCode).HasColumnName("provider_code");
        builder.Property(x => x.Message).HasColumnName("message").HasMaxLength(2000);
        builder.Property(x => x.RawResponse).HasColumnName("raw_response").HasColumnType("mediumtext");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("datetime(6)");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime(6)");

        builder.HasIndex(x => x.IdempotencyKey)
            .IsUnique()
            .HasDatabaseName("uq_billing_emission_state_key");

        builder.HasIndex(x => new { x.CompanyId, x.Status, x.UpdatedAt })
            .HasDatabaseName("ix_billing_emission_state_company_status");
    }
}
