using System.Globalization;

namespace MonitorAndControl.ScreenTime;

/// <summary>
/// Everything shown to the child on their own desktop, in the language the parent chose for the
/// dashboard (the "UiLanguage" setting). DeviceMon reads that setting itself; the GameHost service
/// gets it from DeviceMon with the browser rules (see ScreenTimeRequest.UiLanguage), because the
/// service does not open the database. Before, all of these messages were in English only.
/// </summary>
public static class ChildText
{
    public static readonly string[] Languages = { "en", "es", "de", "fr", "ru" };

    // PC time (shown by the GameHost service)
    public const string Title = "Title";
    public const string BreakNow = "BreakNow";
    public const string BreakSoon = "BreakSoon";
    public const string BedtimeSoon = "BedtimeSoon";
    public const string PcTimeEndsSoon = "PcTimeEndsSoon";
    public const string AskForPcTime = "AskForPcTime";
    public const string PcTimeAsked = "PcTimeAsked";
    public const string PcTimeAlreadyAsked = "PcTimeAlreadyAsked";
    public const string PcTimeDeclined = "PcTimeDeclined";
    public const string PcTimeAdded = "PcTimeAdded";
    public const string ProgramDenied = "ProgramDenied";
    public const string ProgramAllowed = "ProgramAllowed";
    public const string HomeworkOn = "HomeworkOn";

    // The PIN box shown before signing out at bedtime or when PC time is used up (SignInPassStore)
    public const string PcTimeUsedUp = "PcTimeUsedUp";
    public const string PinPrompt = "PinPrompt";
    public const string PinLabel = "PinLabel";
    public const string PinTimeLabel = "PinTimeLabel";
    public const string PinAllowButton = "PinAllowButton";
    public const string PinSigningOut = "PinSigningOut";
    public const string PinTooShort = "PinTooShort";
    public const string PinChecking = "PinChecking";
    public const string PinWrong = "PinWrong";
    public const string PinLocked = "PinLocked";
    public const string PinUnavailable = "PinUnavailable";
    public const string PinAllowed = "PinAllowed";
    public const string PinPassEndsSoon = "PinPassEndsSoon";
    public const string PinPassUntilLine = "PinPassUntilLine";
    // "Ask for more time" in that box (SignInAsks)
    public const string AskPrompt = "AskPrompt";
    public const string AskButton = "AskButton";
    public const string AskSending = "AskSending";
    public const string AskWaiting = "AskWaiting";
    public const string AskCountdown = "AskCountdown";
    public const string AskAgainAt = "AskAgainAt";
    public const string AskFailed = "AskFailed";
    public const string AskGranted = "AskGranted";

    // New programs and websites (shown by DeviceMon)
    public const string ProgramNotAllowed = "ProgramNotAllowed";
    public const string ProgramIsNew = "ProgramIsNew";
    public const string ProgramStillWaiting = "ProgramStillWaiting";
    public const string SiteAsk = "SiteAsk";
    public const string SiteAsked = "SiteAsked";
    public const string SiteAlreadyAsked = "SiteAlreadyAsked";
    public const string SiteAllowed = "SiteAllowed";
    public const string SiteDeclined = "SiteDeclined";

    // More time for an app (the button on the limit warning)
    public const string AppAskButton = "AppAskButton";
    public const string AppAsked = "AppAsked";
    public const string AppAlreadyAsked = "AppAlreadyAsked";
    public const string AppGranted = "AppGranted";
    public const string AppDeclined = "AppDeclined";

    // The "time left" icon
    public const string TimeLeftTitle = "TimeLeftTitle";
    public const string Loading = "Loading";
    public const string LockedUntil = "LockedUntil";
    public const string PcTimeLeftLine = "PcTimeLeftLine";
    public const string PcTimeLeftTip = "PcTimeLeftTip";
    public const string ItIsBedtime = "ItIsBedtime";
    public const string BedtimeInLine = "BedtimeInLine";
    public const string BedtimeInTip = "BedtimeInTip";
    public const string HomeworkUntilLine = "HomeworkUntilLine";
    public const string HomeworkUntilTip = "HomeworkUntilTip";
    public const string AppUsedUp = "AppUsedUp";
    public const string AppTimeLeftLine = "AppTimeLeftLine";
    public const string AppTimeLeftTip = "AppTimeLeftTip";
    public const string NoLimitsLine = "NoLimitsLine";
    public const string NoLimitsTip = "NoLimitsTip";
    public const string LessThanAMinute = "LessThanAMinute";

    /// <summary>A supported two-letter code ("es-AR" and "ES" give "es"); anything else gives English.</summary>
    public static string Normalize(string? language)
    {
        var code = (language ?? "").Trim().ToLowerInvariant();
        if (code.Length > 2 && (code[2] == '-' || code[2] == '_')) code = code[..2];
        return Array.IndexOf(Languages, code) >= 0 ? code : "en";
    }

    public static bool IsSupported(string? language) =>
        Array.IndexOf(Languages, (language ?? "").Trim().ToLowerInvariant()) >= 0;

    /// <summary>The text for <paramref name="key"/> with {0}, {1}... filled in.</summary>
    public static string Get(string? language, string key, params object[] args)
    {
        var lang = Normalize(language);
        if (!Table.TryGetValue(key, out var texts)) return key;
        var template = texts.TryGetValue(lang, out var text) ? text : texts["en"];
        return args.Length == 0 ? template : string.Format(CultureInfo.InvariantCulture, template, args);
    }

    /// <summary>"1 minute", "5 minutes" in the language's own words (Russian: the form after "через" and "на").</summary>
    public static string Minutes(string? language, long count)
    {
        var n = Math.Max(0, count);
        return Normalize(language) switch
        {
            "es" => n == 1 ? "1 minuto" : $"{n} minutos",
            "de" => n == 1 ? "1 Minute" : $"{n} Minuten",
            "fr" => n <= 1 ? $"{n} minute" : $"{n} minutes",
            "ru" => $"{n} " + (n % 10 == 1 && n % 100 != 11 ? "минуту"
                : n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? "минуты" : "минут"),
            _ => n == 1 ? "1 minute" : $"{n} minutes"
        };
    }

    /// <summary>A short time span: "2h 10m" and "25m" in English, "2 h 10 min" in Spanish.</summary>
    public static string Duration(string? language, long seconds)
    {
        var lang = Normalize(language);
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        if (t.TotalMinutes < 1) return Get(lang, LessThanAMinute);
        var (h, m) = lang switch
        {
            "de" => ("Std.", "Min."),
            "ru" => ("ч", "мин"),
            "es" or "fr" => ("h", "min"),
            _ => ("h", "m")
        };
        var separator = lang == "en" ? "" : " ";
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}{separator}{h} {t.Minutes}{separator}{m}"
            : $"{(int)t.TotalMinutes}{separator}{m}";
    }

    private static Dictionary<string, string> T(string en, string es, string de, string fr, string ru) =>
        new() { ["en"] = en, ["es"] = es, ["de"] = de, ["fr"] = fr, ["ru"] = ru };

    internal static readonly IReadOnlyDictionary<string, Dictionary<string, string>> Table = new Dictionary<string, Dictionary<string, string>>
    {
        [Title] = T(
            "Monitor & Control - PC time",
            "Monitor & Control - Tiempo de PC",
            "Monitor & Control - PC-Zeit",
            "Monitor & Control - Temps PC",
            "Monitor & Control - Время за ПК"),
        [BreakNow] = T(
            "Time for a break of {0}. The PC locks now and can be used again at {1}.",
            "Es hora de un descanso de {0}. La PC se bloquea ahora y podrás volver a usarla a las {1}.",
            "Zeit für eine Pause von {0}. Der PC wird jetzt gesperrt und kann ab {1} Uhr wieder benutzt werden.",
            "C'est l'heure d'une pause de {0}. Le PC se verrouille maintenant et pourra être utilisé à nouveau à {1}.",
            "Пора сделать перерыв на {0}. Компьютер сейчас заблокируется, им снова можно будет пользоваться в {1}."),
        [BreakSoon] = T(
            "A break of {0} starts in about {1}. Save your work.",
            "En aproximadamente {1} empieza un descanso de {0}. Guarda tu trabajo.",
            "In etwa {1} beginnt eine Pause von {0}. Speichere deine Arbeit.",
            "Une pause de {0} commence dans environ {1}. Enregistrez votre travail.",
            "Примерно через {1} начнется перерыв на {0}. Сохраните свою работу."),
        [BedtimeSoon] = T(
            "Bedtime in about {0}. Save your work - you will be signed out then.",
            "En aproximadamente {0} es la hora de dormir. Guarda tu trabajo: en ese momento se cerrará tu sesión.",
            "In etwa {0} ist Schlafenszeit. Speichere deine Arbeit – dann wirst du abgemeldet.",
            "L'heure du coucher est dans environ {0}. Enregistrez votre travail : votre session sera alors fermée.",
            "Примерно через {0} наступит время сна. Сохраните свою работу: тогда сеанс будет завершен."),
        [PcTimeEndsSoon] = T(
            "About {0} of PC time left today. Save your work - you will be signed out when time runs out.",
            "Tu tiempo de PC de hoy se termina en aproximadamente {0}. Guarda tu trabajo: cuando se acabe, se cerrará tu sesión.",
            "Deine PC-Zeit für heute endet in etwa {0}. Speichere deine Arbeit – wenn sie abgelaufen ist, wirst du abgemeldet.",
            "Votre temps PC pour aujourd'hui se termine dans environ {0}. Enregistrez votre travail : votre session sera fermée quand le temps sera écoulé.",
            "Время за ПК на сегодня закончится примерно через {0}. Сохраните свою работу: когда время выйдет, сеанс будет завершен."),
        [AskForPcTime] = T(
            "Ask your parent for more time?",
            "¿Pedirles más tiempo a tus padres?",
            "Deine Eltern um mehr Zeit bitten?",
            "Demander plus de temps à vos parents ?",
            "Попросить у родителей больше времени?"),
        [PcTimeAsked] = T(
            "Your parent has been asked. You will be told if they add time.",
            "Ya se les preguntó a tus padres. Te avisaremos si te dan más tiempo.",
            "Deine Eltern wurden gefragt. Du erfährst es, wenn sie dir mehr Zeit geben.",
            "Vos parents ont été prévenus. Vous serez informé s'ils ajoutent du temps.",
            "Родителям отправлен запрос. Вы получите сообщение, если они добавят время."),
        [PcTimeAlreadyAsked] = T(
            "Your parent has already been asked. Please wait for their answer.",
            "Ya se les preguntó a tus padres. Espera su respuesta.",
            "Deine Eltern wurden schon gefragt. Bitte warte auf ihre Antwort.",
            "Vos parents ont déjà été prévenus. Merci d'attendre leur réponse.",
            "Родителям уже отправлен запрос. Пожалуйста, дождитесь ответа."),
        [PcTimeDeclined] = T(
            "Your parent did not add more time this time.",
            "Esta vez tus padres no te dieron más tiempo.",
            "Deine Eltern haben dir diesmal keine zusätzliche Zeit gegeben.",
            "Vos parents n'ont pas ajouté de temps cette fois-ci.",
            "На этот раз родители не добавили время."),
        [PcTimeAdded] = T(
            "Your parent added {0} of PC time for today.",
            "Tus padres te dieron {0} más de tiempo de PC por hoy.",
            "Deine Eltern haben dir heute {0} zusätzliche PC-Zeit gegeben.",
            "Vos parents ont ajouté {0} de temps PC pour aujourd'hui.",
            "Родители добавили вам {0} времени за ПК на сегодня."),
        [ProgramDenied] = T(
            "Your parent did not allow {0}.",
            "Tus padres no permitieron {0}.",
            "Deine Eltern haben {0} nicht erlaubt.",
            "Vos parents n'ont pas autorisé {0}.",
            "Родители не разрешили {0}."),
        [ProgramAllowed] = T(
            "Your parent allowed {0}. You can open it now.",
            "Tus padres permitieron {0}. Ya puedes abrirlo.",
            "Deine Eltern haben {0} erlaubt. Du kannst es jetzt öffnen.",
            "Vos parents ont autorisé {0}. Vous pouvez l'ouvrir maintenant.",
            "Родители разрешили {0}. Теперь его можно открыть."),
        [HomeworkOn] = T(
            "Homework mode is on until {0}. Games and entertainment are blocked until then.",
            "El modo deberes está activo hasta las {0}. Hasta entonces, los juegos y el entretenimiento están bloqueados.",
            "Der Hausaufgabenmodus ist bis {0} Uhr aktiv. Bis dahin sind Spiele und Unterhaltung gesperrt.",
            "Le mode devoirs est actif jusqu'à {0}. Les jeux et les divertissements sont bloqués jusque-là.",
            "Режим уроков включен до {0}. До этого времени игры и развлечения заблокированы."),

        [PcTimeUsedUp] = T(
            "Your PC time for today is used up.",
            "Se terminó tu tiempo de PC de hoy.",
            "Deine PC-Zeit für heute ist aufgebraucht.",
            "Votre temps PC pour aujourd'hui est écoulé.",
            "Время за ПК на сегодня закончилось."),
        [PinPrompt] = T(
            "If your parent is with you, they can type the PIN here to give you more time.",
            "Si tus padres están contigo, pueden escribir el PIN aquí para darte más tiempo.",
            "Wenn deine Eltern bei dir sind, können sie hier die PIN eingeben, um dir mehr Zeit zu geben.",
            "Si vos parents sont avec vous, ils peuvent saisir le code PIN ici pour vous donner plus de temps.",
            "Если родители рядом, они могут ввести здесь PIN-код, чтобы дать вам больше времени."),
        [PinLabel] = T("Parent's PIN", "PIN de tus padres", "PIN deiner Eltern", "Code PIN des parents", "PIN-код родителей"),
        [PinTimeLabel] = T("More time", "Más tiempo", "Mehr Zeit", "Temps supplémentaire", "Дополнительное время"),
        [PinAllowButton] = T("Allow", "Permitir", "Erlauben", "Autoriser", "Разрешить"),
        [PinSigningOut] = T(
            "Signing out in {0} seconds.",
            "La sesión se cerrará en {0} segundos.",
            "Abmeldung in {0} Sekunden.",
            "Fermeture de la session dans {0} secondes.",
            "Сеанс завершится через {0} с."),
        [PinTooShort] = T(
            "The PIN has at least {0} characters.",
            "El PIN tiene al menos {0} caracteres.",
            "Die PIN hat mindestens {0} Zeichen.",
            "Le code PIN comporte au moins {0} caractères.",
            "PIN-код содержит не менее {0} символов."),
        [PinChecking] = T("Checking...", "Comprobando...", "Wird geprüft...", "Vérification...", "Проверка..."),
        [PinWrong] = T(
            "Wrong PIN. Attempts left: {0}.",
            "PIN incorrecto. Intentos restantes: {0}.",
            "Falsche PIN. Verbleibende Versuche: {0}.",
            "Code PIN incorrect. Essais restants : {0}.",
            "Неверный PIN-код. Осталось попыток: {0}."),
        [PinLocked] = T(
            "Too many wrong attempts. The PIN can be used again at {0}.",
            "Demasiados intentos incorrectos. El PIN se podrá volver a usar a las {0}.",
            "Zu viele falsche Versuche. Die PIN kann ab {0} Uhr wieder benutzt werden.",
            "Trop d'essais incorrects. Le code PIN pourra être réutilisé à {0}.",
            "Слишком много неверных попыток. PIN-код можно будет снова использовать в {0}."),
        [PinUnavailable] = T(
            "The PIN cannot be checked right now.",
            "Ahora no se puede comprobar el PIN.",
            "Die PIN kann gerade nicht geprüft werden.",
            "Le code PIN ne peut pas être vérifié pour le moment.",
            "Сейчас нельзя проверить PIN-код."),
        [PinAllowed] = T(
            "Done. You can use the PC until {0}.",
            "Listo. Puedes usar la PC hasta las {0}.",
            "Erledigt. Du kannst den PC bis {0} Uhr benutzen.",
            "C'est fait. Vous pouvez utiliser le PC jusqu'à {0}.",
            "Готово. Компьютером можно пользоваться до {0}."),
        [PinPassEndsSoon] = T(
            "Your extra time ends in about {0}. Save your work - you will be signed out then.",
            "Tu tiempo extra termina en aproximadamente {0}. Guarda tu trabajo: en ese momento se cerrará tu sesión.",
            "Deine zusätzliche Zeit endet in etwa {0}. Speichere deine Arbeit – dann wirst du abgemeldet.",
            "Votre temps supplémentaire se termine dans environ {0}. Enregistrez votre travail : votre session sera alors fermée.",
            "Дополнительное время закончится примерно через {0}. Сохраните свою работу: тогда сеанс будет завершен."),
        [PinPassUntilLine] = T(
            "Extra time from your parent until {0}.",
            "Tiempo extra de tus padres hasta las {0}.",
            "Zusätzliche Zeit von deinen Eltern bis {0} Uhr.",
            "Temps supplémentaire accordé par vos parents jusqu'à {0}.",
            "Дополнительное время от родителей до {0}."),
        [AskPrompt] = T(
            "Your parent can give you more time from their phone.",
            "Tus padres pueden darte más tiempo desde su teléfono.",
            "Deine Eltern können dir vom Handy aus mehr Zeit geben.",
            "Vos parents peuvent vous donner plus de temps depuis leur téléphone.",
            "Родители могут дать вам больше времени со своего телефона."),
        [AskButton] = T("Ask for more time", "Pedir más tiempo", "Um mehr Zeit bitten", "Demander plus de temps", "Попросить ещё времени"),
        [AskSending] = T(
            "Asking your parent...",
            "Preguntando a tus padres...",
            "Deine Eltern werden gefragt...",
            "Envoi de la demande à vos parents...",
            "Отправляем просьбу родителям..."),
        [AskWaiting] = T(
            "Your parent has been asked. The PC locks in a few seconds: sign in again to see if they gave you more time. Without an answer by {0}, you will be signed out.",
            "Ya se les preguntó a tus padres. La PC se bloqueará en unos segundos: vuelve a iniciar sesión para ver si te dieron más tiempo. Si no responden antes de las {0}, se cerrará tu sesión.",
            "Deine Eltern wurden gefragt. Der PC wird in wenigen Sekunden gesperrt: Melde dich wieder an, um zu sehen, ob sie dir mehr Zeit gegeben haben. Ohne Antwort bis {0} Uhr wirst du abgemeldet.",
            "Vos parents ont été prévenus. Le PC se verrouille dans quelques secondes : reconnectez-vous pour voir s'ils vous ont donné plus de temps. Sans réponse avant {0}, votre session sera fermée.",
            "Родители получили вашу просьбу. Через несколько секунд компьютер заблокируется: войдите снова, чтобы узнать, дали ли они больше времени. Если ответа не будет до {0}, сеанс будет завершен."),
        [AskCountdown] = T(
            "Waiting for the answer: {0}",
            "Esperando la respuesta: {0}",
            "Warten auf die Antwort: {0}",
            "En attente de la réponse : {0}",
            "Ожидание ответа: {0}"),
        [AskAgainAt] = T(
            "You can ask your parent for more time again at {0}.",
            "Podrás volver a pedirles más tiempo a tus padres a las {0}.",
            "Du kannst deine Eltern ab {0} Uhr wieder um mehr Zeit bitten.",
            "Vous pourrez redemander plus de temps à vos parents à {0}.",
            "Снова попросить родителей о дополнительном времени можно будет в {0}."),
        [AskFailed] = T(
            "Your parent could not be asked right now.",
            "Ahora no se les pudo preguntar a tus padres.",
            "Deine Eltern konnten gerade nicht gefragt werden.",
            "Impossible de prévenir vos parents pour le moment.",
            "Сейчас не удалось отправить просьбу родителям."),
        [AskGranted] = T(
            "Your parent gave you more time: you can use the PC until {0}.",
            "Tus padres te dieron más tiempo: puedes usar la PC hasta las {0}.",
            "Deine Eltern haben dir mehr Zeit gegeben: Du kannst den PC bis {0} Uhr benutzen.",
            "Vos parents vous ont donné plus de temps : vous pouvez utiliser le PC jusqu'à {0}.",
            "Родители дали вам больше времени: компьютером можно пользоваться до {0}."),

        [ProgramNotAllowed] = T(
            "Your parent has not allowed {0} on this PC.",
            "Tus padres no permitieron {0} en esta PC.",
            "Deine Eltern haben {0} auf diesem PC nicht erlaubt.",
            "Vos parents n'ont pas autorisé {0} sur ce PC.",
            "Родители не разрешили {0} на этом компьютере."),
        [ProgramIsNew] = T(
            "{0} is new on this PC, so your parent has to allow it first. They have been asked.",
            "{0} es nuevo en esta PC, así que tus padres tienen que permitirlo primero. Ya se les preguntó.",
            "{0} ist neu auf diesem PC, deshalb müssen deine Eltern es zuerst erlauben. Sie wurden gefragt.",
            "{0} est nouveau sur ce PC : vos parents doivent d'abord l'autoriser. Ils ont été prévenus.",
            "{0} — новая программа на этом компьютере, поэтому сначала ее должны разрешить родители. Им отправлен запрос."),
        [ProgramStillWaiting] = T(
            "{0} is still waiting for your parent's OK.",
            "{0} todavía espera el permiso de tus padres.",
            "{0} wartet noch auf das OK deiner Eltern.",
            "{0} attend toujours l'accord de vos parents.",
            "{0} все еще ждет разрешения родителей."),
        [SiteAsk] = T(
            "{0} is blocked on this PC. Ask your parent to allow it?",
            "{0} está bloqueado en esta PC. ¿Pedirles a tus padres que lo permitan?",
            "{0} ist auf diesem PC gesperrt. Deine Eltern bitten, es zu erlauben?",
            "{0} est bloqué sur ce PC. Demander à vos parents de l'autoriser ?",
            "{0} заблокирован на этом компьютере. Попросить родителей разрешить его?"),
        [SiteAsked] = T(
            "Your parent has been asked about {0}. You will be told their answer.",
            "Ya se les preguntó a tus padres por {0}. Te avisaremos su respuesta.",
            "Deine Eltern wurden wegen {0} gefragt. Du erfährst ihre Antwort.",
            "Vos parents ont été interrogés au sujet de {0}. Vous serez informé de leur réponse.",
            "Родителям отправлен запрос о {0}. Вы узнаете их ответ."),
        [SiteAlreadyAsked] = T(
            "Your parent has already been asked about {0}. Please wait for their answer.",
            "Ya se les preguntó a tus padres por {0}. Espera su respuesta.",
            "Deine Eltern wurden wegen {0} schon gefragt. Bitte warte auf ihre Antwort.",
            "Vos parents ont déjà été interrogés au sujet de {0}. Merci d'attendre leur réponse.",
            "Родителям уже отправлен запрос о {0}. Пожалуйста, дождитесь ответа."),
        [SiteAllowed] = T(
            "Your parent allowed {0}. It opens within a minute.",
            "Tus padres permitieron {0}. Se podrá abrir en menos de un minuto.",
            "Deine Eltern haben {0} erlaubt. Es lässt sich in spätestens einer Minute öffnen.",
            "Vos parents ont autorisé {0}. Le site s'ouvrira d'ici une minute.",
            "Родители разрешили {0}. Сайт откроется в течение минуты."),
        [SiteDeclined] = T(
            "Your parent did not allow {0} this time.",
            "Esta vez tus padres no permitieron {0}.",
            "Deine Eltern haben {0} diesmal nicht erlaubt.",
            "Vos parents n'ont pas autorisé {0} cette fois-ci.",
            "На этот раз родители не разрешили {0}."),

        [AppAskButton] = T(
            "Ask for more time",
            "Pedir más tiempo",
            "Um mehr Zeit bitten",
            "Demander plus de temps",
            "Попросить больше времени"),
        [AppAsked] = T(
            "Your parent has been asked for more time on {0}. You will be told their answer.",
            "Ya se les pidió a tus padres más tiempo para {0}. Te avisaremos su respuesta.",
            "Deine Eltern wurden um mehr Zeit für {0} gebeten. Du erfährst ihre Antwort.",
            "Vos parents ont reçu votre demande de temps supplémentaire pour {0}. Vous serez informé de leur réponse.",
            "Родителям отправлен запрос на дополнительное время для {0}. Вы узнаете их ответ."),
        [AppAlreadyAsked] = T(
            "Your parent has already been asked for more time on {0}. Please wait for their answer.",
            "Ya se les pidió a tus padres más tiempo para {0}. Espera su respuesta.",
            "Deine Eltern wurden schon um mehr Zeit für {0} gebeten. Bitte warte auf ihre Antwort.",
            "Vos parents ont déjà reçu votre demande de temps supplémentaire pour {0}. Merci d'attendre leur réponse.",
            "Родителям уже отправлен запрос на дополнительное время для {0}. Пожалуйста, дождитесь ответа."),
        [AppGranted] = T(
            "Your parent added {0} for {1} today. You can open it again.",
            "Tus padres te dieron {0} más para {1} por hoy. Ya puedes volver a abrirlo.",
            "Deine Eltern haben dir heute {0} mehr für {1} gegeben. Du kannst es wieder öffnen.",
            "Vos parents ont ajouté {0} pour {1} aujourd'hui. Vous pouvez le rouvrir.",
            "Родители добавили {0} для {1} на сегодня. Его снова можно открыть."),
        [AppDeclined] = T(
            "Your parent did not add more time for {0} this time.",
            "Esta vez tus padres no te dieron más tiempo para {0}.",
            "Deine Eltern haben dir diesmal keine zusätzliche Zeit für {0} gegeben.",
            "Vos parents n'ont pas ajouté de temps pour {0} cette fois-ci.",
            "На этот раз родители не добавили время для {0}."),

        [TimeLeftTitle] = T("Time left", "Tiempo restante", "Verbleibende Zeit", "Temps restant", "Оставшееся время"),
        [Loading] = T("Loading...", "Cargando...", "Wird geladen...", "Chargement...", "Загрузка..."),
        [LockedUntil] = T(
            "This PC is locked until {0}.",
            "Esta PC está bloqueada hasta las {0}.",
            "Dieser PC ist bis {0} Uhr gesperrt.",
            "Ce PC est verrouillé jusqu'à {0}.",
            "Компьютер заблокирован до {0}."),
        [PcTimeLeftLine] = T(
            "PC time left today: {0}.",
            "Tiempo de PC que te queda hoy: {0}.",
            "Verbleibende PC-Zeit heute: {0}.",
            "Temps PC restant aujourd'hui : {0}.",
            "Осталось времени за ПК сегодня: {0}."),
        [PcTimeLeftTip] = T(
            "PC time left {0}",
            "Tiempo de PC: quedan {0}",
            "PC-Zeit: noch {0}",
            "Temps PC : encore {0}",
            "Время за ПК: еще {0}"),
        [ItIsBedtime] = T("It is bedtime.", "Es hora de dormir.", "Es ist Schlafenszeit.", "C'est l'heure du coucher.", "Пора спать."),
        [BedtimeInLine] = T(
            "Bedtime in {0}.",
            "Hora de dormir en {0}.",
            "Schlafenszeit in {0}.",
            "Heure du coucher dans {0}.",
            "Время сна через {0}."),
        [BedtimeInTip] = T("Bedtime in {0}", "Hora de dormir en {0}", "Schlafenszeit in {0}", "Coucher dans {0}", "Сон через {0}"),
        [HomeworkUntilLine] = T(
            "Homework mode until {0}.",
            "Modo deberes hasta las {0}.",
            "Hausaufgabenmodus bis {0} Uhr.",
            "Mode devoirs jusqu'à {0}.",
            "Режим уроков до {0}."),
        [HomeworkUntilTip] = T("Homework until {0}", "Deberes hasta las {0}", "Hausaufgaben bis {0}", "Devoirs jusqu'à {0}", "Уроки до {0}"),
        [AppUsedUp] = T(
            "{0}: no time left today (used {1}).",
            "{0}: no te queda tiempo hoy (usaste {1}).",
            "{0}: heute keine Zeit mehr ({1} genutzt).",
            "{0} : plus de temps aujourd'hui (utilisé : {1}).",
            "{0}: на сегодня время закончилось (использовано {1})."),
        [AppTimeLeftLine] = T(
            "{0}: {1} left of {2}.",
            "{0}: te quedan {1} de {2}.",
            "{0}: noch {1} von {2}.",
            "{0} : il reste {1} sur {2}.",
            "{0}: осталось {1} из {2}."),
        [AppTimeLeftTip] = T("{0} {1} left", "{0}: quedan {1}", "{0}: noch {1}", "{0} : encore {1}", "{0}: еще {1}"),
        [NoLimitsLine] = T(
            "No time limits are set for this account right now.",
            "Ahora mismo no hay límites de tiempo para esta cuenta.",
            "Für dieses Konto gibt es gerade keine Zeitlimits.",
            "Aucune limite de temps n'est définie pour ce compte pour le moment.",
            "Сейчас для этой учетной записи нет ограничений по времени."),
        [NoLimitsTip] = T(
            "No time limits right now",
            "Sin límites de tiempo ahora",
            "Gerade keine Zeitlimits",
            "Aucune limite de temps pour le moment",
            "Сейчас нет ограничений по времени"),
        [LessThanAMinute] = T("less than a minute", "menos de un minuto", "weniger als eine Minute", "moins d'une minute", "меньше минуты"),
    };
}
