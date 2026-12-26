using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Ticket.Shared.Data;

public static class DatabaseSeeder
{
    public static readonly Guid DemoUser1Id = Guid.Parse("11111111-1111-1111-1111-111111111101");
    public static readonly Guid DemoUser2Id = Guid.Parse("11111111-1111-1111-1111-111111111102");
    public static readonly Guid DemoUser3Id = Guid.Parse("11111111-1111-1111-1111-111111111103");
    public static readonly Guid DefaultAdminId = Guid.Parse("11111111-1111-1111-1111-111111111199");

    private const string InitialMigrationId = "20261226021621_InitialCreate";
    private const string EfProductVersion = "10.0.0";

    public static async Task SeedAsync(
        TicketingDbContext db,
        UserManager<User>? userManager = null,
        RoleManager<IdentityRole<Guid>>? roleManager = null,
        SeedOptions? seedOptions = null,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.IsSqlServer())
        {
            await BaselineLegacySchemaIfNeededAsync(db, cancellationToken);
            await db.Database.MigrateAsync(cancellationToken);
        }
        else
        {
            await db.Database.EnsureCreatedAsync(cancellationToken);
        }

        if (userManager is not null && roleManager is not null && seedOptions is not null)
        {
            await SeedIdentityAccountsAsync(db, userManager, roleManager, seedOptions, cancellationToken);
        }
        else if (!await db.Users.AnyAsync(cancellationToken))
        {
            // Standalone context-only seed fallback (unit tests without Identity DI)
            var users = new List<User>
            {
                new()
                {
                    Id = DemoUser1Id,
                    FullName = "Nguyễn Văn An",
                    Email = "an.nv@ictu.edu.vn",
                    UserName = "an.nv@ictu.edu.vn",
                    NormalizedEmail = "AN.NV@ICTU.EDU.VN",
                    NormalizedUserName = "AN.NV@ICTU.EDU.VN",
                    PhoneNumber = "0912345101",
                    EmailConfirmed = true,
                    LockoutEnabled = true,
                    SecurityStamp = Guid.NewGuid().ToString()
                },
                new()
                {
                    Id = DemoUser2Id,
                    FullName = "Trần Thị Bình",
                    Email = "binh.tt@ictu.edu.vn",
                    UserName = "binh.tt@ictu.edu.vn",
                    NormalizedEmail = "BINH.TT@ICTU.EDU.VN",
                    NormalizedUserName = "BINH.TT@ICTU.EDU.VN",
                    PhoneNumber = "0912345102",
                    EmailConfirmed = true,
                    LockoutEnabled = true,
                    SecurityStamp = Guid.NewGuid().ToString()
                },
                new()
                {
                    Id = DemoUser3Id,
                    FullName = "Lê Hoàng Cường",
                    Email = "cuong.lh@ictu.edu.vn",
                    UserName = "cuong.lh@ictu.edu.vn",
                    NormalizedEmail = "CUONG.LH@ICTU.EDU.VN",
                    NormalizedUserName = "CUONG.LH@ICTU.EDU.VN",
                    PhoneNumber = "0912345103",
                    EmailConfirmed = true,
                    LockoutEnabled = true,
                    SecurityStamp = Guid.NewGuid().ToString()
                }
            };

            await db.Users.AddRangeAsync(users, cancellationToken);
        }

        var sampleEvents = BuildSampleEvents();
        var existingById = await db.Events.ToDictionaryAsync(e => e.Id, cancellationToken);

        foreach (var sample in sampleEvents)
        {
            if (!existingById.TryGetValue(sample.Id, out var existing))
            {
                await db.Events.AddAsync(sample, cancellationToken);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(existing.ImageUrl))
                {
                    existing.ImageUrl = sample.ImageUrl;
                }

                if (existing.Id == Guid.Parse("22222222-2222-2222-2222-222222222203")
                    && existing.Venue == "Hội trường A1 - ĐH CNTT & TT")
                {
                    existing.Venue = sample.Venue;
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedIdentityAccountsAsync(
        TicketingDbContext db,
        UserManager<User> userManager,
        RoleManager<IdentityRole<Guid>> roleManager,
        SeedOptions seedOptions,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(seedOptions.DemoPassword) ||
            string.IsNullOrWhiteSpace(seedOptions.AdminPassword))
        {
            throw new InvalidOperationException(
                "Missing Seed:DemoPassword or Seed:AdminPassword configuration.");
        }

        foreach (var roleName in new[] { UserRoles.Admin, UserRoles.Customer })
        {
            if (!await roleManager.RoleExistsAsync(roleName))
            {
                var roleResult = await roleManager.CreateAsync(new IdentityRole<Guid>(roleName));
                if (!roleResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Could not create role '{roleName}': {string.Join(", ", roleResult.Errors.Select(e => e.Description))}");
                }
            }
        }

        var seeds = new (Guid Id, string FullName, string Email, string Phone, string Role, string Password)[]
        {
            (DefaultAdminId, "Quản trị viên Hệ thống", "admin@eventticket.local", "0900000099", UserRoles.Admin, seedOptions.AdminPassword),
            (DemoUser1Id, "Nguyễn Văn An", "an.nv@ictu.edu.vn", "0912345101", UserRoles.Customer, seedOptions.DemoPassword),
            (DemoUser2Id, "Trần Thị Bình", "binh.tt@ictu.edu.vn", "0912345102", UserRoles.Customer, seedOptions.DemoPassword),
            (DemoUser3Id, "Lê Hoàng Cường", "cuong.lh@ictu.edu.vn", "0912345103", UserRoles.Customer, seedOptions.DemoPassword)
        };

        foreach (var item in seeds)
        {
            var normalizedEmail = userManager.NormalizeEmail(item.Email);
            var existing = await db.Users.FirstOrDefaultAsync(
                u => u.Id == item.Id || u.NormalizedEmail == normalizedEmail,
                cancellationToken);

            if (existing is null)
            {
                var newUser = new User
                {
                    Id = item.Id,
                    FullName = item.FullName,
                    Email = item.Email,
                    UserName = item.Email,
                    PhoneNumber = item.Phone,
                    EmailConfirmed = true,
                    LockoutEnabled = true,
                    CreatedAt = DateTimeOffset.UtcNow
                };

                var createRes = await userManager.CreateAsync(newUser, item.Password);
                if (!createRes.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Could not seed user '{item.Email}': {string.Join(", ", createRes.Errors.Select(e => e.Description))}");
                }

                await userManager.AddToRoleAsync(newUser, item.Role);
                continue;
            }

            if (string.IsNullOrWhiteSpace(existing.UserName))
            {
                await userManager.SetUserNameAsync(existing, item.Email);
            }

            if (string.IsNullOrWhiteSpace(existing.NormalizedEmail))
            {
                await userManager.UpdateNormalizedEmailAsync(existing);
            }

            var needsSave = false;
            if (!existing.EmailConfirmed)
            {
                existing.EmailConfirmed = true;
                needsSave = true;
            }

            if (!existing.LockoutEnabled)
            {
                existing.LockoutEnabled = true;
                needsSave = true;
            }

            if (needsSave)
            {
                await userManager.UpdateAsync(existing);
            }

            if (string.IsNullOrWhiteSpace(existing.SecurityStamp))
            {
                await userManager.UpdateSecurityStampAsync(existing);
            }

            if (string.IsNullOrWhiteSpace(existing.PasswordHash))
            {
                var pwdRes = await userManager.AddPasswordAsync(existing, item.Password);
                if (!pwdRes.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Could not backfill password for '{item.Email}': {string.Join(", ", pwdRes.Errors.Select(e => e.Description))}");
                }
            }

            var roles = await userManager.GetRolesAsync(existing);
            if (roles.Count == 0)
            {
                await userManager.AddToRoleAsync(existing, item.Role);
            }
        }
    }

    private static List<Event> BuildSampleEvents()
    {
        var baseDate = new DateTimeOffset(2027, 1, 15, 19, 0, 0, TimeSpan.FromHours(7));

        return
        [
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222201"),
                Title = "Vietnam Cloud & Distributed Systems Summit",
                Venue = "Trung tâm Hội nghị Quốc gia, Hà Nội",
                EventDate = baseDate,
                Category = "Hội thảo công nghệ",
                Description = "Hội thảo chuyên sâu về hệ thống phân tán, RabbitMQ, Microservices và Cloud Native.",
                TotalTickets = 50,
                AvailableTickets = 50,
                Price = 250000,
                ImageUrl = "/images/events/tech-summit.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222202"),
                Title = "Đêm nhạc Acoustic Mùa Đông",
                Venue = "Nhà hát Lớn Thái Nguyên",
                EventDate = baseDate.AddDays(5),
                Category = "Âm nhạc",
                Description = "Đêm nhạc mộc kết hợp giao lưu ban nhạc sinh viên giữa không gian ấm áp.",
                TotalTickets = 20,
                AvailableTickets = 20,
                Price = 150000,
                ImageUrl = "/images/events/acoustic-night.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222203"),
                Title = "Workshop .NET 10 & Kiến trúc Hướng Sự Kiện",
                Venue = "Hội trường A1 - ĐH CNTT & TT, Thái Nguyên",
                EventDate = baseDate.AddDays(10),
                Category = "Workshop",
                Description = "Thực hành xây dựng Minimal API và Worker Service với .NET 10 và RabbitMQ.",
                TotalTickets = 15,
                AvailableTickets = 15,
                Price = 0,
                ImageUrl = "/images/events/workshop-dev.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222204"),
                Title = "Live Concert: Đêm Ánh Sáng (Vé cuối)",
                Venue = "Sân vận động Mỹ Đình, Hà Nội",
                EventDate = baseDate.AddDays(15),
                Category = "Concert",
                Description = "Sự kiện âm nhạc quy mô lớn — chỉ còn đúng 1 vé cuối cùng để kiểm tra tranh chấp đặt vé.",
                TotalTickets = 100,
                AvailableTickets = 1,
                Price = 500000,
                ImageUrl = "/images/events/concert-stage.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222205"),
                Title = "Tech Expo AI & Robotics (Đã hết vé)",
                Venue = "SECC Quận 7, TP.HCM",
                EventDate = baseDate.AddDays(20),
                Category = "Triển lãm",
                Description = "Triển lãm công nghệ AI & Robotics đã bán hết vé để kiểm tra kịch bản từ chối.",
                TotalTickets = 30,
                AvailableTickets = 0,
                Price = 120000,
                ImageUrl = "/images/events/ai-robotics.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222206"),
                Title = "Saigon Jazz Lounge Night",
                Venue = "Nhà hát Thành phố, TP.HCM",
                EventDate = baseDate.AddDays(24),
                Category = "Âm nhạc",
                Description = "Hòa tấu Jazz & Saxophone cổ điển cùng các nghệ sĩ khách mời quốc tế.",
                TotalTickets = 60,
                AvailableTickets = 60,
                Price = 380000,
                ImageUrl = "/images/events/jazz-lounge.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222207"),
                Title = "Startup Demo Day & AI Pitch 2027",
                Venue = "Trung tâm Đổi mới sáng tạo, Hà Nội",
                EventDate = baseDate.AddDays(28),
                Category = "Hội thảo công nghệ",
                Description = "12 startup công nghệ gọi vốn trực tiếp trước các quỹ đầu tư trong nước.",
                TotalTickets = 80,
                AvailableTickets = 80,
                Price = 0,
                ImageUrl = "/images/events/startup-pitch.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222208"),
                Title = "Đà Nẵng Sunset Indie Fest",
                Venue = "Công viên Biển Đông, Đà Nẵng",
                EventDate = baseDate.AddDays(32),
                Category = "Concert",
                Description = "Đại nhạc hội ngoài trời bên bờ biển với 6 ban nhạc Indie Việt Nam.",
                TotalTickets = 200,
                AvailableTickets = 200,
                Price = 320000,
                ImageUrl = "/images/events/indie-fest.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222209"),
                Title = "Vietnam GameDev & Esports Expo",
                Venue = "Cung Thể thao Tiên Sơn, Đà Nẵng",
                EventDate = baseDate.AddDays(36),
                Category = "Triển lãm",
                Description = "Trải nghiệm trực tiếp hàng loạt tựa game Indie và giải đấu Esports sinh viên.",
                TotalTickets = 150,
                AvailableTickets = 150,
                Price = 180000,
                ImageUrl = "/images/events/gamedev-expo.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222210"),
                Title = "Thái Nguyên Half Marathon 2027",
                Venue = "Quảng trường Võ Nguyên Giáp, Thái Nguyên",
                EventDate = baseDate.AddDays(40),
                Category = "Thể thao",
                Description = "Giải chạy cộng đồng cự ly 5km, 10km và 21km quanh trung tâm thành phố.",
                TotalTickets = 300,
                AvailableTickets = 300,
                Price = 220000,
                ImageUrl = "/images/events/city-marathon.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222211"),
                Title = "Workshop Kubernetes & Observability Thực Chiến",
                Venue = "Toà nhà Viettel, Hà Nội",
                EventDate = baseDate.AddDays(45),
                Category = "Workshop",
                Description = "Thiết lập Prometheus, OpenTelemetry, Serilog và xử lý sự cố container thật.",
                TotalTickets = 40,
                AvailableTickets = 40,
                Price = 350000,
                ImageUrl = "/images/events/workshop-dev.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222212"),
                Title = "Saigon Cloud Native Security Summit",
                Venue = "Gem Center Quận 1, TP.HCM",
                EventDate = baseDate.AddDays(49),
                Category = "Hội thảo công nghệ",
                Description = "Bảo mật API Gateway, Zero Trust và phân quyền OAuth2/OIDC quy mô lớn.",
                TotalTickets = 120,
                AvailableTickets = 120,
                Price = 650000,
                ImageUrl = "/images/events/tech-summit.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222213"),
                Title = "Đêm Nhạc Giao Hưởng Ánh Nến",
                Venue = "Nhà hát Lớn Hà Nội, Hà Nội",
                EventDate = baseDate.AddDays(54),
                Category = "Âm nhạc",
                Description = "Hòa nhạc thính phòng đương đại với dàn nhạc dây và piano cổ điển.",
                TotalTickets = 90,
                AvailableTickets = 90,
                Price = 750000,
                ImageUrl = "/images/events/jazz-lounge.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222214"),
                Title = "ICTU Coding Bootcamp: RabbitMQ & CQRS",
                Venue = "Giảng đường C1 - ĐH CNTT & TT, Thái Nguyên",
                EventDate = baseDate.AddDays(58),
                Category = "Workshop",
                Description = "Buổi chia sẻ miễn phí dành cho sinh viên CNTT về Outbox và Saga Pattern.",
                TotalTickets = 60,
                AvailableTickets = 60,
                Price = 0,
                ImageUrl = "/images/events/workshop-dev.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222215"),
                Title = "Triển Lãm Tự Động Hóa & Robot Công Nghiệp",
                Venue = "ICE Cung Văn hóa Hữu nghị, Hà Nội",
                EventDate = baseDate.AddDays(63),
                Category = "Triển lãm",
                Description = "Trưng bày dây chuyền robot tự hành AMR và cảm biến thị giác máy tính.",
                TotalTickets = 180,
                AvailableTickets = 180,
                Price = 90000,
                ImageUrl = "/images/events/ai-robotics.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222216"),
                Title = "Đêm Nhạc Sinh Viên Thanh Xuân Rực Rỡ",
                Venue = "Sân vận động Bách Khoa, Hà Nội",
                EventDate = baseDate.AddDays(68),
                Category = "Concert",
                Description = "Đêm gala âm nhạc ngoài trời chào mừng sinh viên và các câu lạc bộ nghệ thuật.",
                TotalTickets = 250,
                AvailableTickets = 250,
                Price = 120000,
                ImageUrl = "/images/events/concert-stage.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222217"),
                Title = "Hàn River Night Run 2027",
                Venue = "Cầu Rồng, Đà Nẵng",
                EventDate = baseDate.AddDays(72),
                Category = "Thể thao",
                Description = "Đường chạy đêm xuyên qua các cây cầu biểu tượng của thành phố Đà Nẵng.",
                TotalTickets = 220,
                AvailableTickets = 220,
                Price = 280000,
                ImageUrl = "/images/events/city-marathon.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222218"),
                Title = "Product Design & UX Research Forum",
                Venue = "Dreamplex Quận 3, TP.HCM",
                EventDate = baseDate.AddDays(77),
                Category = "Hội thảo công nghệ",
                Description = "Trao đổi phương pháp thiết kế hệ thống UI nhất quán và đo lường trải nghiệm.",
                TotalTickets = 70,
                AvailableTickets = 70,
                Price = 190000,
                ImageUrl = "/images/events/startup-pitch.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222219"),
                Title = "Lễ Hội Âm Nhạc Sóng Xanh",
                Venue = "Phố đi bộ Nguyễn Huệ, TP.HCM",
                EventDate = baseDate.AddDays(82),
                Category = "Concert",
                Description = "Không gian âm nhạc trẻ trung kết hợp nghệ thuật ánh sáng tương tác ngoài trời.",
                TotalTickets = 300,
                AvailableTickets = 300,
                Price = 550000,
                ImageUrl = "/images/events/indie-fest.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222220"),
                Title = "Ngày Hội Game Indie & Đồ Họa 3D",
                Venue = "Nhà thi đấu Tân Bình, TP.HCM",
                EventDate = baseDate.AddDays(88),
                Category = "Triển lãm",
                Description = "Giao lưu với các studio game độc lập và trải nghiệm công nghệ dựng hình thực tế ảo.",
                TotalTickets = 160,
                AvailableTickets = 160,
                Price = 140000,
                ImageUrl = "/images/events/gamedev-expo.jpg",
                IsOpen = true
            }
        ];
    }

    /// <summary>
    /// If the database schema was previously created with EnsureCreatedAsync, record InitialCreate
    /// in __EFMigrationsHistory so MigrateAsync does not fail trying to recreate existing tables.
    /// </summary>
    private static async Task BaselineLegacySchemaIfNeededAsync(TicketingDbContext db, CancellationToken cancellationToken)
    {
        if (!await db.Database.CanConnectAsync(cancellationToken))
        {
            return;
        }

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            var connection = db.Database.GetDbConnection();
            var openedHere = connection.State != ConnectionState.Open;
            if (openedHere)
            {
                await connection.OpenAsync(cancellationToken);
            }

            try
            {
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = $"""
                    IF OBJECT_ID(N'[__EFMigrationsHistory]', N'U') IS NULL
                       AND OBJECT_ID(N'[Events]', N'U') IS NOT NULL
                    BEGIN
                        CREATE TABLE [__EFMigrationsHistory] (
                            [MigrationId] nvarchar(150) NOT NULL,
                            [ProductVersion] nvarchar(32) NOT NULL,
                            CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
                        );
                        INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
                        VALUES (N'{InitialMigrationId}', N'{EfProductVersion}');
                    END
                    """;
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }
            finally
            {
                if (openedHere)
                {
                    await connection.CloseAsync();
                }
            }
        });
    }
}
