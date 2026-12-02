using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Poliedro.Billing.Domain.Billing;

namespace Poliedro.Billing.Infraestructure.Persistence.Mysql.EntityFramework.EntityConfigurations;

public sealed class BillingEmissionConfiguration : IEntityTypeConfiguration<BillingEmission>
{
    public void Configure(EntityTypeBuilder<BillingEmission> builder)
    {
        builder.ToTable("billing_emission").HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.CompanyProviderId).HasColumnName("company_provider_id");
        builder.Property(x => x.ProviderId).HasColumnName("provider_id");
        builder.Property(x => x.ResolutionId).HasColumnName("resolution_id");
        builder.Property(x => x.DocumentType).HasColumnName("document_type").HasMaxLength(20);
        builder.Property(x => x.Prefix).HasColumnName("prefix").HasMaxLength(30);
        builder.Property(x => x.PosNumber).HasColumnName("pos_number").HasMaxLength(100);
        builder.Property(x => x.Consecutive).HasColumnName("consecutive").HasMaxLength(50);
        builder.Property(x => x.DocumentKey).HasColumnName("document_key").HasMaxLength(200);
        builder.Property(x => x.QrCode).HasColumnName("qr_code").HasColumnType("text");
        builder.Property(x => x.Success).HasColumnName("success");
        builder.Property(x => x.Message).HasColumnName("message").HasMaxLength(2000);
        builder.Property(x => x.ProviderCode).HasColumnName("provider_code");
        builder.Property(x => x.RawResponse).HasColumnName("raw_response").HasColumnType("mediumtext");
        builder.Property(x => x.EmittedAt).HasColumnName("emitted_at").HasColumnType("datetime(6)");
        builder.HasIndex(x => new { x.CompanyId, x.EmittedAt }).HasDatabaseName("ix_billing_emission_company_date");
        builder.HasIndex(x => new { x.ResolutionId, x.Consecutive }).HasDatabaseName("ix_billing_emission_resolution_consecutive");
    }
}
