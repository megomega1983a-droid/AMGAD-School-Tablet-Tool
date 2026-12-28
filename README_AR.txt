AMGAD School Tablet Tool - النسخة السابعة V7 (فتح Brom ذاتي الاحتواء + تعطيل كتابات Brom، قراءة ADB/PIT زي V5/V6)
============================================================================================================

ما الجديد في V7 (مقارنة بـV6 المسلمة، وV5/V6 لم يُلمسا):
------------------------------------------------------
1) مشروع Brom المنشور ذاتي الاحتواء فعليًا هذه المرة: نشر ويندوز win-x64 self-contained بـ.NET 9 داخل BromModule/publish (228 ملف). Brom.exe حجمه 156160 بايت وهاشه SHA256 يبدأ 6265dfb1...، وBrom.dll المُعدَّل حجمه 299008 بايت وهاشه يبدأ 55aa77ff.... النشر multi-file (مش single-file) عشان مكتبات Avalonia الأصلية تشتغل على ويندوز من غير استخراج مؤقت.
2) زرار Open Brom Module في الأداة الأساسية بقى مفعّل: بيتحقق من BromModule/publish/Brom.exe بالنسبة لمسار الـexe الأساسي، وبيطلقه كعملية خارجية من فولدر النشر بتاعه، وبيكتب في السجل Done أو رسالة خطأ واضحة بمكانه المتوقع. لو الملف غائب الأداة ما بتنهارش وبتكمل شغلها.
3) في نسخة Brom الموجودة داخل BromModule فقط (في V7 دي) اتعمل patch مقصود وموثق: أزرار Force BROM وFix Handshake وFRP + MDM وExit BROM (No Format) معطلة صراحة داخل واجهة Brom (IsEnabled=false + Tag=V7Disabled + حراس في الهاندلرز نفسها بيرفضوا أي استدعاء برمجي وبيكتبوا في اللوج). وكمان SetControlsEnabled ما بقاش بيرجع يفعّلها بعد عمليات القراءة. السبب: FRP + MDM وExit BROM كتابة فعلية (Exit BROM بيكتب splloader)، وForce/Fix خطوات تغيير حالة، ولسه فيه قراران معلقان في الجرد: كتابة sec_efs اللي تعليق الكود بينفيها والزرار بينفذها، وسلوك Fix Handshake بعد الرفع.
4) Read Info جوه Brom وStop All لسه شغالين زي ما هما (Read Info قراءة فقط، Stop إلغاء فقط). واجهة Brom أصلًا مفيهاش أزرار Copy/Clear/SNAP موصولة (هاندلر SNAP موجود من غير زرار)، فما اتغيرش حاجة في النقطة دي.

ما لم يتغير (مثبت بتجربتك انت على جهازك في V6):
--------------------------------------------------
- Read Info / Refresh بالـADB: قرأ SM-M115F بنجاح (Model/Android/AP/BL/CP/CSC/Security Patch، وLock/FRP دايمًا N/A via ADB).
- Probe / Read PIT في Download mode: قرأ PIT من 82 بارتيشن (12288 بايت) على COM15 بنجاح. ده قراءة PIT فقط، مسار الكتابة FlashPackages مش موجود في نسخة المحرك المدمجة ومش بيتنادى، وثبتناه بالبحث في الكود (لا يوجد أي استدعاء FlashPackages(...)).
- كل أزرار الأداة الأساسية Format / Remove MDM / Disable Knox وكل الكتابات لأي موديل لسه معطلة Placeholder زي V5/V6.
- زر Check Brom Module Files باقي زي ما هو: 11 ملف في نفس المسارات بالحجوم زي V6، وبيكتب OK/MISSING من غير ما يطلق حاجة.

التوزيع كما هو في Concept 2:
----------------------------
- شريط Device Info فوق، لوحة عمليات شمال قابلة للتمرير (45%)، لوحة Activity Log يمين (55%)، Copy/Clear كاملين، وشريط READY منفصل.
- قسم SM-T509 Brom Module (GitHub, isolated) في اللوحة الشمال: Check Brom Module Files + Open Brom Module (مفعّل في V7) + سطور حالة.

محتويات الحزمة Ready:
----------------------
- AMGAD School Tablet Tool.exe (نشر V7، win-x64 self-contained single-file، PE32+ GUI) جنبه ملفات cor3 الخمسة الأصلية (D3DCompiler_47_cor3.dll وPenImc_cor3.dll وPresentationNative_cor3.dll وvcruntime140_cor3.dll وwpfgfx_cor3.dll) في نفس الفولدر.
- adb.exe + AdbWinApi.dll + AdbWinUsbApi.dll بجانب الـexe لقراءة ADB.
- BromModule: سورس Brom الكامل (Avalonia/.NET 9) بالـpatch بتاع V7، ولودرات loaders/T509 وصور bins/t509 في مساراتها، وفولدر publish فيه Brom.exe ذاتي الاحتواء وملفاته وloaders/bins منسوخة جواه كمان من النشر نفسه. PathManager بتاع Brom بيحل الجذر من مكان Brom.exe وبيطلع لفوق لحد BromModule (فيه Brom.sln)، فالمسارات loaders/T509 وbins/t509 بتتوجد صح.
- ملف AdbWinUnbApi.dll المستثنى في V5/V6 (ملف ELF ARM، مش DLL ويندوز) لسه مستثنى هنا.

ما لم يُثبت بعد (بصراحة):
--------------------------
- الأداة الأساسية V7 وBrom.exe لم يُشغَّلا هنا على ويندوز حقيقي ولا على أي جهاز. إثبات الفتح على ويندوز هو تجربتك انت بعد الفك.
- Read Info جوه Brom على تاب T509 في وضع BROM/Diag لم يُجرَّب بعد.
- أي كتابة/فورمات/FRP/MDM لسه معطلة ومش مثبتة لحد ما نحسم قرارات الجرد (sec_efs وFix Handshake) ونراجعها سوا.

اختبارك المقترح بعد الفك:
-------------------------
1) فك الأجزاء من .001 فقط في فولدر جديد، وشغّل AMGAD School Tablet Tool.exe من جوه فولدر AMGAD-School-Tablet-Tool.
2) دوس Check Brom Module Files: المتوقع 11/11 ملف OK.
3) دوس Open Brom Module: المتوقع نافذة Brom تفتح، Force BROM وFix Handshake وFRP + MDM وExit BROM باينة معطلة، وRead Info وStop All شغالين. دوس Read Info جوه Brom اختياريًا كقراءة فقط.
4) Read Info الأساسي وProbe / Read PIT زي V6 بالضبط (PIT محتاج الجهاز في Download mode فعلًا).

الجرد الكامل لعمليات Brom والتعارضات: T509_BROM_INVENTORY_AR.txt (فيه قسم V7 في أوله بيوصف الـpatch).
نسخ V5 وV6 المسلمة لم تتغير (هاشاتها اتأكدت قبل الشغل: V6 Ready يبدأ ec148d2d... وسورس V6 يبدأ 1a7090a5...).
