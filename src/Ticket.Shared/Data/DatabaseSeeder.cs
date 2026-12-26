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

        var legacyStockImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "/images/events/tech-summit.jpg",
            "/images/events/acoustic-night.jpg",
            "/images/events/workshop-dev.jpg",
            "/images/events/concert-stage.jpg",
            "/images/events/ai-robotics.jpg",
            "/images/events/jazz-lounge.jpg",
            "/images/events/startup-pitch.jpg",
            "/images/events/indie-fest.jpg",
            "/images/events/gamedev-expo.jpg",
            "/images/events/city-marathon.jpg"
        };

        var migratedTicketGoSeedImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "/images/events/tg-06-anh-tu-lyly.jpg",
            "/images/events/tg-07-lua-tuoi-20.jpg",
            "/images/events/tg-08-dat-g-tam-dao.jpg",
            "/images/events/tg-09-heritage-danang.jpg",
            "/images/events/tg-11-workshop-terrarium.jpg",
            "/images/events/tg-12-tinh-hoa-bac-bo.jpg",
            "/images/events/tg-13-a-o-show.jpg",
            "/images/events/tg-15-metashow-hcm.jpg",
            "/images/events/tg-16-tet-van-loc.jpg",
            "/images/events/tg-17-ban-cung-hanoi.jpg",
            "/images/events/tg-18-chao-show.jpg",
            "/images/events/tg-20-van-mieu-night.jpg"
        };

        var sampleEvents = BuildSampleEvents();
        var existingById = await db.Events.ToDictionaryAsync(e => e.Id, cancellationToken);

        foreach (var sample in sampleEvents)
        {
            if (!existingById.TryGetValue(sample.Id, out var existing))
            {
                await db.Events.AddAsync(sample, cancellationToken);
            }
            else if (string.IsNullOrWhiteSpace(existing.ImageUrl) ||
                     legacyStockImages.Contains(existing.ImageUrl) ||
                     (migratedTicketGoSeedImages.Contains(existing.ImageUrl) &&
                      (!string.Equals(existing.ImageUrl, sample.ImageUrl, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(existing.Title, sample.Title, StringComparison.Ordinal))))
            {
                existing.Title = sample.Title;
                existing.Venue = sample.Venue;
                existing.EventDate = sample.EventDate;
                existing.Category = sample.Category;
                existing.Description = sample.Description;
                existing.Price = sample.Price;
                existing.ImageUrl = sample.ImageUrl;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await BackfillConfirmedBookingPassesAsync(db, cancellationToken);
    }

    private static async Task BackfillConfirmedBookingPassesAsync(TicketingDbContext db, CancellationToken cancellationToken)
    {
        var confirmedWithoutPasses = await db.Bookings
            .Include(b => b.Event)
            .Include(b => b.TicketPasses)
            .Where(b => b.Status == BookingStatus.Confirmed && !b.TicketPasses.Any())
            .ToListAsync(cancellationToken);

        if (confirmedWithoutPasses.Count == 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var booking in confirmedWithoutPasses)
        {
            if (booking.TotalAmount == 0m && booking.Event is not null && booking.Event.Price > 0m)
            {
                booking.TotalAmount = booking.Event.Price * booking.Quantity;
            }

            var issuedAt = booking.PaidAt ?? booking.ProcessedAt ?? now;
            var passes = TicketPassFactory.CreateForBooking(booking.Id, booking.EventId, booking.UserId, booking.Quantity, issuedAt);
            await db.TicketPasses.AddRangeAsync(passes, cancellationToken);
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

        var seeds = new List<(Guid Id, string FullName, string Email, string Phone, string Role, string Password)>
        {
            (DefaultAdminId, "Quản trị viên Hệ thống", "admin@eventticket.local", "0900000099", UserRoles.Admin, seedOptions.AdminPassword),
            (DemoUser1Id, "Nguyễn Văn An", "an.nv@ictu.edu.vn", "0912345101", UserRoles.Customer, seedOptions.DemoPassword),
            (DemoUser2Id, "Trần Thị Bình", "binh.tt@ictu.edu.vn", "0912345102", UserRoles.Customer, seedOptions.DemoPassword),
            (DemoUser3Id, "Lê Hoàng Cường", "cuong.lh@ictu.edu.vn", "0912345103", UserRoles.Customer, seedOptions.DemoPassword)
        };

        var realisticCustomers = new (string FullName, string Email, string Phone)[]
        {
            ("Phạm Minh Tuấn", "tuan.pm@ictu.edu.vn", "0912345201"),
            ("Vũ Thị Thảo", "thao.vt@ictu.edu.vn", "0912345202"),
            ("Đỗ Quang Huy", "huy.dq@ictu.edu.vn", "0912345203"),
            ("Bùi Ngọc Linh", "linh.bn@ictu.edu.vn", "0912345204"),
            ("Hoàng Đức Anh", "anh.hd@ictu.edu.vn", "0912345205"),
            ("Đặng Thu Trang", "trang.dt@ictu.edu.vn", "0912345206"),
            ("Ngô Văn Nam", "nam.nv@ictu.edu.vn", "0912345207"),
            ("Lý Thị Hương", "huong.lt@ictu.edu.vn", "0912345208"),
            ("Trịnh Công Minh", "minh.tc@ictu.edu.vn", "0912345209"),
            ("Phan Thanh Hà", "ha.pt@ictu.edu.vn", "0912345210")
        };

        for (var i = 0; i < realisticCustomers.Length; i++)
        {
            var customer = realisticCustomers[i];
            seeds.Add((
                Guid.Parse($"11111111-1111-1111-1111-1111111112{(i + 1):00}"),
                customer.FullName,
                customer.Email,
                customer.Phone,
                UserRoles.Customer,
                seedOptions.DemoPassword));
        }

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
        var vnOffset = TimeSpan.FromHours(7);

        return
        [
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222201"),
                Title = "Hòa nhạc Your Beethoven - Pianist Nguyễn Đức Anh",
                Venue = "Phòng Hòa nhạc Nhỏ - Học viện Âm nhạc Quốc gia Việt Nam, Hà Nội",
                EventDate = new DateTimeOffset(2027, 1, 22, 20, 0, 0, vnOffset),
                Category = "Âm nhạc",
                Description = "Đêm hòa nhạc The Beloved Sonatas tưởng niệm 200 năm ngày mất Ludwig van Beethoven cùng nghệ sĩ piano Nguyễn Đức Anh.",
                TotalTickets = 50,
                AvailableTickets = 50,
                Price = 300000,
                ImageUrl = "/images/events/tg-01-beethoven.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222202"),
                Title = "Đêm nhạc Phú Quang: Điều Giản Dị",
                Venue = "Cung Văn hóa Lao động Hữu nghị Việt - Xô, Hà Nội",
                EventDate = new DateTimeOffset(2027, 3, 27, 20, 0, 0, vnOffset),
                Category = "Âm nhạc",
                Description = "Đêm nhạc Phú Quang với sự tham gia của Ngọc Anh, Quang Hà, Tuấn Hiệp, Hoàng Quyên và Mai Diệu Ly.",
                TotalTickets = 20,
                AvailableTickets = 20,
                Price = 500000,
                ImageUrl = "/images/events/tg-02-phu-quang.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222203"),
                Title = "Liveshow Ra Mắt Nhóm Nhạc SOLPA - Thanh Âm Yêu Thương",
                Venue = "Quảng trường Grande - Vinhomes Ocean Park 3, Hưng Yên",
                EventDate = new DateTimeOffset(2027, 1, 27, 19, 30, 0, vnOffset),
                Category = "Concert",
                Description = "Đêm nhạc ra mắt miễn phí vé mời của nhóm nhạc SOLPA tại Quảng trường Grande - Ocean City.",
                TotalTickets = 15,
                AvailableTickets = 15,
                Price = 0,
                ImageUrl = "/images/events/tg-03-solpa-live.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222204"),
                Title = "Lululola Show Đà Lạt: Văn Mai Hương (Vé cuối)",
                Venue = "Đồi Cà Ri Dê - Sân khấu Lululola, Đà Lạt",
                EventDate = new DateTimeOffset(2027, 1, 16, 17, 0, 0, vnOffset),
                Category = "Concert",
                Description = "Liveshow Văn Mai Hương cùng Khánh An Band giữa hoàng hôn Đà Lạt — chỉ còn đúng 1 vé cuối cùng.",
                TotalTickets = 100,
                AvailableTickets = 1,
                Price = 520000,
                ImageUrl = "/images/events/tg-04-van-mai-huong.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222205"),
                Title = "Triển lãm Tương tác Đa giác quan Van Gogh Timeless (Đã hết vé)",
                Venue = "Tầng 1 UDIC Westlake Building - Phú Thượng, Hà Nội",
                EventDate = new DateTimeOffset(2027, 2, 10, 9, 0, 0, vnOffset),
                Category = "Triển lãm",
                Description = "Triển lãm nghệ thuật đa giác quan Van Gogh Timeless tại Hà Nội — suất vé hiện đã bán hết.",
                TotalTickets = 30,
                AvailableTickets = 0,
                Price = 180000,
                ImageUrl = "/images/events/tg-05-van-gogh-hanoi.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222206"),
                Title = "Anh Trai \"Say Hi\" Concert 2027 - TP.HCM",
                Venue = "Trung tâm Hội chợ & Triển lãm Sài Gòn (SECC), Quận 7, TP.HCM",
                EventDate = new DateTimeOffset(2027, 1, 10, 19, 0, 0, vnOffset),
                Category = "Concert",
                Description = "Đại nhạc hội quy tụ dàn nghệ sĩ Anh Trai Say Hi trên sân khấu ngoài trời quy mô hàng đầu tại TP.HCM.",
                TotalTickets = 120,
                AvailableTickets = 120,
                Price = 950000,
                ImageUrl = "/images/events/tb-02-say-hi-2027.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222207"),
                Title = "Live Concert Lửa Tuổi 20 - 30 Năm Một Chặng Đường",
                Venue = "Trung tâm Hội nghị Quốc gia, Hà Nội",
                EventDate = new DateTimeOffset(2027, 1, 8, 20, 0, 0, vnOffset),
                Category = "Concert",
                Description = "Đêm nhạc hội tụ Trọng Tấn, Đăng Dương, Việt Hoàn, Anh Thơ và Lan Anh kỷ niệm 30 năm ca hát.",
                TotalTickets = 120,
                AvailableTickets = 120,
                Price = 450000,
                ImageUrl = "/images/events/tg-07-lua-tuoi-20.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222208"),
                Title = "Lễ Trao Giải Golden Disc Lần Thứ 41 in Hanoi",
                Venue = "Trung tâm Triển lãm Việt Nam (VEC), Đông Anh, Hà Nội",
                EventDate = new DateTimeOffset(2027, 1, 5, 18, 30, 0, vnOffset),
                Category = "Concert",
                Description = "Sự kiện âm nhạc quốc tế The 41st Golden Disc Awards quy tụ nhiều nghệ sĩ K-Pop hàng đầu tại Hà Nội.",
                TotalTickets = 150,
                AvailableTickets = 150,
                Price = 1500000,
                ImageUrl = "/images/events/tb-01-golden-disc.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222209"),
                Title = "Nhà Hát Kịch IDECAF: Tấm Cám Đại Chiến!",
                Venue = "Nhà hát Kịch IDECAF, Quận 1, TP.HCM",
                EventDate = new DateTimeOffset(2027, 1, 14, 19, 30, 0, vnOffset),
                Category = "Văn hóa nghệ thuật",
                Description = "Vở kịch cổ tích hài hước đặc sắc của sân khấu IDECAF cùng dàn nghệ sĩ Đình Toàn, Đại Nghĩa, Mỹ Duyên.",
                TotalTickets = 180,
                AvailableTickets = 180,
                Price = 380000,
                ImageUrl = "/images/events/tb-03-idecaf-tam-cam.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222210"),
                Title = "Show Thực Cảnh Ký Ức Hội An - Hoi An Memories Show",
                Venue = "Đảo Ký Ức Hội An, Quảng Nam",
                EventDate = new DateTimeOffset(2027, 2, 20, 20, 0, 0, vnOffset),
                Category = "Văn hóa nghệ thuật",
                Description = "Sân khấu thực cảnh ngoài trời quy mô hàng trăm diễn viên tái hiện 400 năm phố cổ Hội An.",
                TotalTickets = 300,
                AvailableTickets = 300,
                Price = 300000,
                ImageUrl = "/images/events/tg-10-ky-uc-hoi-an.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222211"),
                Title = "Hẹn Mây Show: Quân A.P - Đêm Nhạc Gây Thương Nhớ",
                Venue = "Khu du lịch Hẹn Mây, Tam Đảo, Phú Thọ",
                EventDate = new DateTimeOffset(2027, 1, 25, 19, 30, 0, vnOffset),
                Category = "Âm nhạc",
                Description = "Đêm nhạc acoustic giữa sương mù Tam Đảo cùng giọng ca Quân A.P với loạt ca khúc ballad nổi bật.",
                TotalTickets = 80,
                AvailableTickets = 80,
                Price = 699000,
                ImageUrl = "/images/events/tb-05-quan-ap.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222212"),
                Title = "VinPalace: Đất Nước Thiên Hùng Ca",
                Venue = "Nhà hát VinPalace Cổ Loa, Đông Anh, Hà Nội",
                EventDate = new DateTimeOffset(2027, 2, 4, 19, 30, 0, vnOffset),
                Category = "Văn hóa nghệ thuật",
                Description = "Chương trình nghệ thuật sử thi hoành tráng kết hợp công nghệ sân khấu hiện đại tại VinPalace.",
                TotalTickets = 220,
                AvailableTickets = 220,
                Price = 100000,
                ImageUrl = "/images/events/tb-06-thien-hung-ca.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222213"),
                Title = "Workshop Vẽ Tranh Acrylic: The Forest Whisper",
                Venue = "Fairy Tale Art Studio, Quận 1, TP.HCM",
                EventDate = new DateTimeOffset(2027, 2, 14, 14, 0, 0, vnOffset),
                Category = "Workshop",
                Description = "Trải nghiệm vẽ tranh màu acrylic chủ đề khu rừng cổ tích cùng họa sĩ hướng dẫn và đồ uống tự chọn.",
                TotalTickets = 45,
                AvailableTickets = 45,
                Price = 390000,
                ImageUrl = "/images/events/tb-07-workshop-acrylic.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222214"),
                Title = "Workshop Nến Thơm & Sáp Thơm | The Chill Aroma",
                Venue = "Studio The Chill Aroma - Đống Đa, Hà Nội",
                EventDate = new DateTimeOffset(2027, 3, 14, 14, 0, 0, vnOffset),
                Category = "Workshop",
                Description = "Tự pha chế tinh dầu, đổ nến thơm thủ công và trang trí sáp thơm theo phong cách riêng.",
                TotalTickets = 60,
                AvailableTickets = 60,
                Price = 99000,
                ImageUrl = "/images/events/tg-14-workshop-nenthom.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222215"),
                Title = "Lễ Hội Hoa Tết Vạn Phúc 2027",
                Venue = "Khu đô thị Vạn Phúc City, TP. Thủ Đức, TP.HCM",
                EventDate = new DateTimeOffset(2027, 2, 26, 8, 30, 0, vnOffset),
                Category = "Triển lãm",
                Description = "Không gian triển lãm hoa xuân rực rỡ kết hợp tiểu cảnh check-in và phố ẩm thực cuối tuần.",
                TotalTickets = 240,
                AvailableTickets = 240,
                Price = 50000,
                ImageUrl = "/images/events/tb-08-le-hoi-hoa.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222216"),
                Title = "The Heritage Show Đà Nẵng - Di Sản Văn Hóa Miền Trung",
                Venue = "Nhà hát An Hải - 02 Vũ Văn Dũng, Đà Nẵng",
                EventDate = new DateTimeOffset(2027, 4, 2, 19, 30, 0, vnOffset),
                Category = "Văn hóa nghệ thuật",
                Description = "Chương trình nghệ thuật tái hiện di sản văn hóa, âm nhạc và trang phục truyền thống miền Trung.",
                TotalTickets = 200,
                AvailableTickets = 200,
                Price = 400000,
                ImageUrl = "/images/events/tg-09-heritage-danang.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222217"),
                Title = "Trải Nghiệm Bay Dù Lượn Ngắm Núi Rừng Sa Pa",
                Venue = "Điểm bay Đèo Ô Quy Hồ, Sa Pa, Lào Cai",
                EventDate = new DateTimeOffset(2027, 4, 8, 8, 0, 0, vnOffset),
                Category = "Thể thao",
                Description = "Bay dù lượn đôi cùng phi công chuyên nghiệp trên thung lũng Mường Hoa hùng vĩ tại Sa Pa.",
                TotalTickets = 40,
                AvailableTickets = 40,
                Price = 2190000,
                ImageUrl = "/images/events/tb-10-duluon-sapa.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222218"),
                Title = "SAO NHẬP NGŨ Festival & Concert - Day 4",
                Venue = "Sân vận động Quốc gia Mỹ Đình, Hà Nội",
                EventDate = new DateTimeOffset(2027, 1, 18, 19, 30, 0, vnOffset),
                Category = "Concert",
                Description = "Đêm đại nhạc hội Sao Nhập Ngũ kết hợp trình diễn ánh sáng và các màn kết hợp bùng nổ tại Mỹ Đình.",
                TotalTickets = 140,
                AvailableTickets = 140,
                Price = 800000,
                ImageUrl = "/images/events/tb-04-sao-nhap-ngu.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222219"),
                Title = "Chillpark Tam Đảo: Tăng Phúc - Đừng Chờ Anh Nữa",
                Venue = "DMB Coffee Tổ Dân Phố 1, Tam Đảo, Phú Thọ",
                EventDate = new DateTimeOffset(2027, 1, 1, 19, 30, 0, vnOffset),
                Category = "Âm nhạc",
                Description = "Liveshow đầu năm tại Tam Đảo của Tăng Phúc cùng khách mời Trung Quang và Bình Văn Band.",
                TotalTickets = 160,
                AvailableTickets = 160,
                Price = 750000,
                ImageUrl = "/images/events/tg-19-tang-phuc-tamdao.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222220"),
                Title = "Vietnam Pro-Am Basketball Championship",
                Venue = "Trung tâm TDTT Thanh Trì, Hà Nội",
                EventDate = new DateTimeOffset(2027, 3, 20, 18, 0, 0, vnOffset),
                Category = "Thể thao",
                Description = "Giải bóng rổ bán chuyên toàn quốc quy tụ các đội bóng mạnh nhất tranh tài vòng chung kết tại Hà Nội.",
                TotalTickets = 180,
                AvailableTickets = 180,
                Price = 49000,
                ImageUrl = "/images/events/tb-09-basketball.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222221"),
                Title = "Hẹn Mây Show: Đan Trường, Phương Thanh & Lam Trường",
                Venue = "Sky Garden Tam Đảo Complex - Tam Đảo, Phú Thọ",
                EventDate = new DateTimeOffset(2027, 2, 3, 19, 30, 0, vnOffset),
                Category = "Âm nhạc",
                Description = "Đêm nhạc thanh xuân Làn Sóng Xanh quy tụ Đan Trường, Phương Thanh và Lam Trường tại Tam Đảo.",
                TotalTickets = 120,
                AvailableTickets = 120,
                Price = 899000,
                ImageUrl = "/images/events/tb-11-dan-truong.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
                Title = "Đêm Nhạc Đinh Mạnh Ninh & K.O: Xa Mùa Yêu Dấu",
                Venue = "Phòng trà Bến Thành, Quận 1, TP.HCM",
                EventDate = new DateTimeOffset(2027, 2, 19, 20, 0, 0, vnOffset),
                Category = "Âm nhạc",
                Description = "Không gian âm nhạc ấm cúng tại Phòng trà Bến Thành cùng giọng ca nội lực Đinh Mạnh Ninh và khách mời K.O.",
                TotalTickets = 90,
                AvailableTickets = 90,
                Price = 300000,
                ImageUrl = "/images/events/tb-12-dinh-manh-ninh.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222223"),
                Title = "Nhà Hát Kịch IDECAF: Một Ngày Làm Vua",
                Venue = "Nhà hát Kịch IDECAF, Quận 1, TP.HCM",
                EventDate = new DateTimeOffset(2027, 2, 7, 19, 30, 0, vnOffset),
                Category = "Văn hóa nghệ thuật",
                Description = "Vở kịch cổ trang hài hước ăn khách của sân khấu IDECAF với dàn nghệ sĩ Đại Nghĩa, Đình Toàn, Mỹ Duyên.",
                TotalTickets = 160,
                AvailableTickets = 160,
                Price = 350000,
                ImageUrl = "/images/events/tb-13-idecaf-vua.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222224"),
                Title = "Show Thực Cảnh Tinh Hoa Bắc Bộ (Quốc Oai)",
                Venue = "Sân khấu Tuần Châu Quốc Oai, Hà Nội",
                EventDate = new DateTimeOffset(2027, 3, 6, 19, 30, 0, vnOffset),
                Category = "Văn hóa nghệ thuật",
                Description = "Vở diễn thực cảnh trên mặt hồ dưới chân núi Thầy tôn vinh văn hóa dân gian vùng đồng bằng Bắc Bộ.",
                TotalTickets = 220,
                AvailableTickets = 220,
                Price = 350000,
                ImageUrl = "/images/events/tg-12-tinh-hoa-bac-bo.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222225"),
                Title = "Art Workshop: Làm Bánh Kem Matcha Dâu Tây",
                Venue = "Ceremonial Kitchen Studio, Quận 3, TP.HCM",
                EventDate = new DateTimeOffset(2027, 2, 22, 14, 0, 0, vnOffset),
                Category = "Workshop",
                Description = "Tự tay làm và trang trí bánh kem matcha dâu tây cùng nguyên liệu chuẩn Nhật và hướng dẫn 1-1.",
                TotalTickets = 40,
                AvailableTickets = 40,
                Price = 420000,
                ImageUrl = "/images/events/tb-14-art-matcha.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222226"),
                Title = "Tour Đêm Văn Miếu - Tinh Hoa Đạo Học",
                Venue = "Di tích Văn Miếu - Quốc Tử Giám, Hà Nội",
                EventDate = new DateTimeOffset(2027, 4, 15, 19, 45, 0, vnOffset),
                Category = "Triển lãm",
                Description = "Hành trình ánh sáng nghệ thuật và trình chiếu 3D Mapping tại khu Thái Học, Văn Miếu - Quốc Tử Giám.",
                TotalTickets = 160,
                AvailableTickets = 160,
                Price = 199000,
                ImageUrl = "/images/events/tg-20-van-mieu-night.jpg",
                IsOpen = true
            },
            new()
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222227"),
                Title = "Trải Nghiệm Bắn Cung Thể Thao AFC Hà Nội",
                Venue = "CLB Bắn cung AFC - Long Biên, Hà Nội",
                EventDate = new DateTimeOffset(2027, 4, 12, 9, 0, 0, vnOffset),
                Category = "Thể thao",
                Description = "Gói trải nghiệm bắn cung thể thao ngoài trời kèm thiết bị chuẩn và huấn luyện viên hướng dẫn 1-1.",
                TotalTickets = 120,
                AvailableTickets = 120,
                Price = 120000,
                ImageUrl = "/images/events/tg-17-ban-cung-hanoi.jpg",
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
