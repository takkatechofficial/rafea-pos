# نشر Rafea POS على Railway

هذا الدليل خاص بملفات النشر الموجودة في هذا التحديث. لا يغيّر قاعدة البيانات ولا ينفذ migrations.

## إعداد الخدمة

- استخدم Dockerfile الموجود في جذر المستودع.
- اربط الخدمة بقاعدة PostgreSQL الموجودة بالفعل.
- اترك Railway يحدد المنفذ عبر PORT؛ Dockerfile يستمع على `0.0.0.0:${PORT:-8080}`.
- Dockerfile ينسخ `/src/seed` إلى `/app/seed` ويحافظ على:
  - `ASPNETCORE_ENVIRONMENT=Production`
  - `Seed__Directory=/app/seed/rafea-seed`
  - `Seed__EnableDemoUsers=true`

## متغيرات الخدمة

راجع `RAILWAY_ENV_EXAMPLE.txt`. أضف القيم كمتغيرات في Railway، ولا تضع أسرارًا حقيقية داخل Git.

المتغيرات الأساسية:
- `Database__Provider=PostgreSQL`
- `ConnectionStrings__Default` باستخدام متغيرات خدمة PostgreSQL المرتبطة.
- `Jwt__Key`: سر عشوائي ثابت لا يقل عن 32 بايت.
- `Storage__PrivateProofRoot=/app/api/App_Data`

## التخزين الدائم لإثباتات الدفع

أنشئ Railway Volume واربطه عند المسار:

```text
/app/api/App_Data
```

هذا المسار مخصص للملفات الخاصة، وليس داخل `wwwroot`. اختبر رفع صورة إثبات ثم أعد نشر الخدمة وتأكد من بقاء الصورة قبل اعتماد التحديث.

## Healthcheck

الـ API الموجود في الفرع الحالي يوفّر المسار:

```text
/health
```

استخدمه في Railway Healthcheck. هذا المسار يفحص استجابة التطبيق فقط؛ لا تعتبره فحصًا لاتصال PostgreSQL.

> لم يُضف هذا التحديث endpoint باسم `/health/ready`، لذلك لا تضبط Railway عليه.

## قبل النشر العام

- احتفظ بنسخة احتياطية من PostgreSQL.
- لا تستخدم أوامر reset أو EnsureDeleted.
- راجع PINs التجريبية المعروفة وعطّل/غيّر حسابات الديمو قبل فتح الخدمة للعملاء.
- تحقق من صلاحيات ملفات إثبات الدفع ودوام الـ Volume.
- راقب Deploy Logs ثم اختبر تسجيل الدخول والكاشير والطلبات ورفع الإثبات.
