using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Postgres;

/// <summary>Written by hand. Everyone already here is emailed from now on, as new people are. Safe to run again.</summary>
public partial class EmailEveryone : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            INSERT INTO pounce.notification_destination (id, owner_id, type, name, settings, is_default, enabled, created_at)
            SELECT gen_random_uuid(), u.id, 'Email', 'Email', NULL, true, true, now() FROM pounce."user" u
            WHERE NOT EXISTS (SELECT 1 FROM pounce.notification_destination d WHERE d.owner_id = u.id AND d.type = 'Email')
            """, suppressTransaction: true);

    // Their destinations stay, because they may have changed them since.
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
