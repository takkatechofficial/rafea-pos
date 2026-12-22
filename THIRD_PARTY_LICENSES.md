# تراخيص الطرف الثالث والمصادر المفتوحة (Third-Party Licenses)

يوثّق هذا الملف الخطوط والأيقونات والمكتبات والصور المستخدمة في نظام **«الرافع» (Rafea)** ومطابقتها للاستخدام التجاري.

## 1. الخطوط (Fonts)
| الأصول | الرخصة | الاستخدام |
| --- | --- | --- |
| **IBM Plex Sans Arabic** (Google Fonts) | SIL Open Font License 1.1 (OFL-1.1) | الخط الأساسي للواجهة العربية (تجاري ومجاني) |
| **Cairo** / **Noto Kufi Arabic** (خطوط بديلة) | SIL Open Font License 1.1 (OFL-1.1) | خطوط بديلة احتياطية |

## 2. الأيقونات (Icons)
| المكتبة | الرخصة | الاستخدام |
| --- | --- | --- |
| **Lucide Icons** | ISC License | أيقونات الواجهة (مضمّنة كـ SVG في `RafeaIcon.razor`) |

## 3. مكتبات الواجهة والخادم
| الحزمة / المكتبة | الرخصة | الاستخدام |
| --- | --- | --- |
| **zxing-wasm** | MIT License | فك تشفير الباركود داخل Web Worker (`scanner.worker.js`) |
| **.NET 8 / ASP.NET Core / Blazor WASM / EF Core** | MIT License | إطار الخادم والواجهة والوصول للبيانات |
| **Npgsql.EntityFrameworkCore.PostgreSQL** | PostgreSQL License | مزوّد قاعدة بيانات PostgreSQL |
| **Swashbuckle.AspNetCore** | MIT License | توثيق OpenAPI / Swagger |

## 4. صور بيانات التجربة (Demo Seed)
| المصدر | الرخصة | ملاحظة الاستخدام |
| --- | --- | --- |
| `seed/rafea-seed/images/` (116 صورة بديلة) | خاصة بالمشروع / تجارية حرة | صور موحّدة آمنة للعرض الفوري |
| `seed/rafea-seed/images-real/` (59 صورة حقيقية) | قاعدة البيانات ODbL، الصور CC-BY-SA (Open Food Facts) | للاستخدام التجريبي فقط؛ يُستبدل بصور المحل الخاصة قبل الإطلاق التجاري أو يُبقى الإسناد حسب CC-BY-SA |
