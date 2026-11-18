# Nexus v26.11.27 Release Notes

## English
- **Kestrel Mobile API Endpoint Routing Fix**: Fixed TypeLoadException in ASP.NET Core EndpointRouting reflection by isolating Kestrel API Host service from Obfuscar symbol mangling. Mobile app connect and RPC queries now succeed instantly (HTTP 200).
- **100% Self-Contained Standalone Runtime**: Fully bundled with .NET 10 x64 CoreCLR and native runtimes. Zero prerequisite installation required on client Windows machines.
- **Smart Tab Activation Sync**: Tabs now refresh automatically upon activation when data has changed, with intelligent debouncing and 0% idle CPU usage.
- **Instant Keyboard Navigation**: Keyboard focus is automatically restored on tab switch so shortcuts (F1, F2, F5, Delete, barcode scanners) work on the first keypress.
- **Dedicated Shop Name & Proprietor Architecture**:
  - Registration wizard now includes a dedicated "Shop / Store Name" field.
  - Store Name is shown on MainWindow title and branding.
  - Proprietor / Owner name is preserved and displayed in the legal information block on official A4 Factures and Thermal tickets.
  - Added Proprietor / Owner field in Settings.
- **Isolated Language Systems**: Complete separation between App UI language and Report/Invoice document language with isolated thread UI culture scopes.
- **Stability & AI Settings**: Fixed Gemini API settings save query to safeguard custom shop name.
- **Mobile Phone Companion Ready**: Full support for permanent cloud tunnel and real-time remote phone monitoring over 4G/5G.

---

## العربية
- **إصلاح مسارات واجهة الاتصال (Kestrel API Routing Fix)**: معالجة خطأ `HTTP 500` في توجيه طلبات ASP.NET Core عبر استثناء كلاسات خدمة الـ API من التشفير العشوائي، ليعمل اتصال تطبيق الهاتف بنجاح وسرعة فائقة (HTTP 200).
- **تشغيل ذاتي مستقل بالكامل (100% Self-Contained)**: دمج محرك .NET 10 وجميع مكتبات التشغيل الأساسية مباشرة داخل البرنامج. لا يتطلب تثبيت أي حزم مسبقة على أجهزة الزبائن إطلاقاً.
- **المزامنة الذكية للتبويبات (Smart Tab Sync)**: تحديث تلقائي للبيانات عند الانتقال بين التبويبات بدون أي استهلاك للمعالج (0% CPU).
- **التركيز الفوري للوحة المفاتيح (Keyboard Focus)**: استعادة تركيز لوحة المفاتيح فورياً عند التنقل بين التبويبات لتعمل الاختصارات (F1, F2, F5, Delete وقارئ الباركود) من أول ضغطة.
- **الفصل التام بين اسم المحل واسم المالك**:
  - إضافة حقل مخصص لاسم المتجر التجاري في شاشة التسجيل الأولى.
  - إظهار اسم المتجر في ترويسة نافذة البرنامج الرئيسية.
  - إظهار اسم صاحب المحل / المالك ضمن المعلومات القانونية في الفواتير الرسمية A4 والوصولات الحرارية.
  - إضافة حقل مخصص لصاحب المحل في صفحة الإعدادات.
- **استقلالية أنظمة الترجمة**: فصل تام بين لغة واجهة البرنامج ولغة الفواتير والتقارير.
- **جاهزية تطبيق الهاتف الذكي**: دعم كامل للربط السحابي الدائم المشفر والمتابعة الحية عبر شبكات 4G/5G من خارج المحل.

---

## Français
- **Autonome à 100% (Self-Contained)**: Intégration complète du moteur d'exécution .NET 10 x64. Aucun prérequis à installer sur les postes clients.
- **Synchronisation Intelligente des Onglets**: Rafraîchissement automatique à l'activation des onglets sans consommation CPU (0% CPU).
- **Focus Clavier Immédiat**: Restauration instantanée du focus clavier lors du changement d'onglet (F1, F2, F5, Delete, lecteurs code-barres).
- **Distinction Enseigne & Propriétaire**:
  - Champ dédié au nom du magasin lors de la création du compte.
  - Affichage de l'enseigne dans le titre principal de la fenêtre.
  - Préservation et affichage du nom du Propriétaire / Gérant dans le bloc légal des Factures A4 et tickets de caisse.
  - Champ propriétaire dédié dans les Paramètres.
- **Systèmes de Langues Isolés**: Séparation complète entre la langue de l'interface et celle des documents/factures.
- **Prêt pour l'application Mobile**: Prise en charge complète de la passerelle cloud 4G/5G pour le suivi mobile à distance.
  - Préservation et affichage du nom du Propriétaire / Gérant dans le bloc légal des Factures A4 et tickets de caisse.
  - Champ propriétaire dédié dans les Paramètres.
- **Systèmes de Langues Isolés**: Séparation complète entre la langue de l'interface et celle des documents/factures.
- **Prêt pour l'application Mobile**: Prise en charge complète de la passerelle cloud 4G/5G pour le suivi mobile à distance.
