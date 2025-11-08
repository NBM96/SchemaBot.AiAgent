using System;
using System.Linq;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.EntityFrameworkCore;
using SchemaBot.SettingService.Core;

public class SchemaBotDbContext : DbContext
{
    public SchemaBotDbContext(DbContextOptions<SchemaBotDbContext> options) : base(options) { }

    public DbSet<ApiConfiguration> ApiConfigurations => Set<ApiConfiguration>();
    public DbSet<ContextPrompt> ContextPrompts => Set<ContextPrompt>();
    public DbSet<AuthConfiguration> AuthConfigurations => Set<AuthConfiguration>();
    public DbSet<SchemaFragment> SchemaFragments { get; set; } = null!;


    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // One-to-Many: ApiConfiguration -> ContextPrompts
        modelBuilder.Entity<ApiConfiguration>()
            .HasMany(a => a.ContextPrompts)
            .WithOne(c => c.ApiConfiguration)
            .HasForeignKey(c => c.ApiConfigurationId);

        // One-to-One: ApiConfiguration -> AuthConfig
        modelBuilder.Entity<ApiConfiguration>()
            .HasOne(a => a.AuthConfig)
            .WithOne(a => a.ApiConfiguration)
            .HasForeignKey<AuthConfiguration>(a => a.ApiConfigurationId);

        // One-to-Many: ApiConfiguration -> SchemaFragments
        modelBuilder.Entity<ApiConfiguration>()
            .HasMany(a => a.SchemaFragments)
            .WithOne(s => s.ApiConfiguration)
            .HasForeignKey(s => s.ApiConfigurationId);

        // Fix Embedding storage for ContextPrompt
        modelBuilder.Entity<ContextPrompt>(entity =>
        {
            entity.Property(p => p.Embedding)
                .HasConversion(
                    v => FloatArrayToByteArray(v), // Serialize
                    v => ByteArrayToFloatMemory(v) // Deserialize
                )
                .HasColumnType("BLOB");
        });

        // Fix Embedding storage for SchemaFragment
        modelBuilder.Entity<SchemaFragment>(entity =>
        {
            entity.Property(s => s.Embedding)
                .HasConversion(
                    v => FloatArrayToByteArray(v),
                    v => ByteArrayToFloatMemory(v)
                )
                .HasColumnType("BLOB");
        });
    }

    // Helper: Convert ReadOnlyMemory<float> to byte[]
    private static byte[] FloatArrayToByteArray(ReadOnlyMemory<float> memory)
    {
        var span = memory.Span;
        var byteArray = new byte[span.Length * sizeof(float)];
        MemoryMarshal.AsBytes(span).CopyTo(byteArray);
        return byteArray;
    }

    // Helper: Convert byte[] back to ReadOnlyMemory<float>
    private static ReadOnlyMemory<float> ByteArrayToFloatMemory(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0)
            return ReadOnlyMemory<float>.Empty;

        var floatArray = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
        return new ReadOnlyMemory<float>(floatArray);
    }
}
