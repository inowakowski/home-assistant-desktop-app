# Matter: Google Home, Apple Home, Alexa, SmartThings

*Nowe w wersji 1.15.2, jako wersja testowa: sprawdzona z programowym kontrolerem Matter, a jeszcze nie z hubem Google, Apple, Amazona ani Samsunga.*

Matter to wspólny standard inteligentnego domu. Dzięki niemu HADA udostępnia komputer **bezpośrednio** aplikacjom, które go obsługują, na przykład Google Home. Home Assistant nie jest do tego potrzebny, a połączenia z Home Assistant zostają bez zmian; można używać obu naraz.

Matter jest wyłączony, dopóki go nie włączysz na stronie **Połączenia**, w części **Bez Home Assistant**. Matter jest dostępny w nowym oknie HADA; jeśli przełączyłeś się z powrotem na starsze okno Windows, wróć do nowego, żeby go skonfigurować.

## Co jest potrzebne { #what-you-need }

- **Hub danej aplikacji w domu.** Google Home potrzebuje ekranu albo głośnika Nest, Alexa głośnika Echo, SmartThings swojego huba. Apple Home poradzi sobie bez niego, gdy telefon jest w domu.
- **Ta sama sieć.** Hub i komputer muszą być w jednej sieci. VPN, sieć dla gości i osobna sieć dla urządzeń to inna sieć.
- **IPv6** w tej sieci, przynajmniej między urządzeniami, co zwykle jest włączone.
- **Windows: sieć prywatna.** Instalator wpuszcza aplikacje tylko w sieciach oznaczonych jako prywatne (albo w domenie). Windows oznacza nowe sieci jako *publiczne*, więc sprawdź **Ustawienia → Sieć i internet → Wi-Fi** albo **Ethernet**, otwórz sieć i wybierz **Sieć prywatna**, jeśli jest Twoja. HADA powie, jeśli tego brakuje. W [wersji przenośnej](../getting-started/portable.md), która nie ma instalatora, Windows zapyta za pierwszym razem.
- **Linux: otwarty port**, jeśli działa zapora: UDP 5540 oraz mDNS (UDP 5353).

## HADA nie ma certyfikatu { #hada-is-not-certified }

Produkt z nazwą Matter ma certyfikat Connectivity Standards Alliance, o który mogą się starać tylko jej płacący członkowie. HADA go nie ma i ogłasza się numerem przeznaczonym do testów: producent `0xFFF1`, produkt `0x8000`. Co robią z tym aplikacje:

- **Apple Home** mówi, że akcesorium nie ma certyfikatu, i pozwala je mimo to dodać.
- **Google Home**, i każda aplikacja dodająca urządzenia Matter na telefonie z **Androidem**, zrobi to tylko na koncie Google, które ma projekt z tym numerem. Założenie go jest bezpłatne; patrz niżej.
- **Alexa** i **SmartThings** nie podają, co robią. Trzeba spróbować.

### Projekt dla Google Home { #a-project-for-google-home }

Jednorazowo, w przeglądarce, na koncie Google, którego używa Google Home w telefonie:

1. Otwórz [Google Home Developer Console](https://console.home.google.com/projects), wybierz **Create a project** i nadaj mu nazwę.
2. W projekcie wybierz **Add Matter integration** i przejdź do strony **Setup**.
3. Wpisz nazwę produktu, na przykład *HADA*, i wybierz typ urządzenia: mostek (bridge), jeśli jest na liście.
4. Jako **Vendor ID** wybierz numer testowy `0xFFF1`, a jako **Product ID** wpisz `0x8000`. Zapisz.

Niczego nie trzeba publikować ani wysyłać do sprawdzenia. Żeby ktoś inny w domu mógł dodać komputer na swoim koncie, dodaj go do projektu jako członka. Google opisuje te kroki na stronie [Create a Matter integration](https://developers.home.google.com/matter/integration/create).

## Dodawanie komputera do aplikacji { #adding-the-computer-to-an-app }

1. W HADA: **Połączenia → Matter**, włącz **Udostępniaj ten komputer przez Matter** i zapisz. W Windows wymaga to **Odblokuj edycję**.
2. Wybierz **Pokaż kod**. Przez 15 minut komputer można dodać; w każdym innym czasie kod nie działa.
3. W aplikacji dodaj urządzenie Matter i zeskanuj kod albo wpisz numer, który jest pod nim.

Komputer pojawi się jako mostek z jednym urządzeniem na każdą encję, nazwanym od komputera i encji, na przykład *desk Mute*. W aplikacji można je dowolnie przemianować: zachowa swoje nazwy. Żeby dodać komputer do drugiej aplikacji, pokaż kod jeszcze raz. Wpuścić kolejną może też aplikacja, w której komputer już jest (w Apple Home: **Włącz tryb parowania**); Matter wymaga tego od każdego urządzenia. Wszystkie aplikacje, w których jest komputer, są wypisane na stronie Matter.

## Czego w której aplikacji nie będzie { #what-will-be-missing-in-which-app }

Matter zna rzeczy spotykane w domu, takie jak gniazdka, lampy i czujniki. To, co ma komputer, a czego nie ma w domu, na przykład obciążenie procesora albo aktywne okno, **nie ma odpowiednika w Matter, więc nie pokaże tego żadna aplikacja**, niezależnie od ustawień. Reszta staje się tym, co najbliższe:

| W HADA | W Matter | Google Home | Alexa | Apple Home | SmartThings | Home Assistant |
|---|---|---|---|---|---|---|
| Przełączniki (wyciszenie, nie usypiaj, ciemny motyw, …) | Gniazdko | Tak | Tak | Tak | Tak | Tak |
| Przyciski (blokada, multimedia, …) | Gniazdko, które samo się wyłącza | Tak | Tak | Tak | Tak | Tak |
| Głośność | Głośnik | Tak | **Nie** | Niepewne | Tak | Tak |
| Głośność udostępniona *jako ściemniane gniazdko* | Ściemniane gniazdko | Tak | Tak | Niepewne | Tak | Tak |
| Jasność ekranu | Ściemniane światło | Tak | Tak | Tak | Tak | Tak |
| Czujniki dwustanowe (pokrywa, kamera w użyciu, …) | Czujnik otwarcia, otwarty, gdy włączone | Tak | Tak | Tak | Tak | Tak |
| Użytkownik aktywny | Czujnik obecności | Tak | Tak | Tak | Tak | Tak |
| Poziom baterii | Bateria (PowerSource) | Niepewne | **Nie** | Niepewne | Niepewne | Tak |
| Własne sensory w °C lub °F | Czujnik temperatury | Tak | Tak | Tak | Tak | Tak |
| Własne sensory w lx | Czujnik światła | Tak | Niepewne | Tak | Tak | Tak |
| Szybkie akcje | Przycisk, do automatyzacji | **Nie** | Tak | Niepewne | Tak | Tak |
| Procesor, pamięć, GPU, dyski, sieć | – | **Nie** | **Nie** | **Nie** | **Nie** | **Nie** |
| Aktywne okno, zalogowany użytkownik, co jest odtwarzane, inne teksty | – | **Nie** | **Nie** | **Nie** | **Nie** | **Nie** |
| Powiadomienia, odtwarzacz jako jedna encja | – | **Nie** | **Nie** | **Nie** | **Nie** | **Nie** |

Strona **Połączenia → Matter** mówi to samo o encjach, które **masz włączone**: po jednym wierszu na aplikację z tym, czego nie pokaże, oraz tabela encja po encji. Strona **Encje** przypomina, czego nie pokaże żadna aplikacja.

Tabela jest oparta na tym, co podają twórcy aplikacji, stan na grudzień 2026: [Google](https://developers.home.google.com/matter/supported-devices), [Amazon](https://developer.amazon.com/en-US/docs/alexa/smarthome/supported-matter-device-categories.html), [SmartThings](https://partners.smartthings.com/matter), [Apple](https://support.apple.com/en-us/102135) oraz kod Home Assistant. *Niepewne* znaczy, że twórca tego nie podaje. Co jakiś czas dochodzą nowe rodzaje urządzeń.

### Smart Life i inne aplikacje Tuya { #smart-life-and-other-tuya-apps }

**Smart Life i inne aplikacje firmy Tuya nie obsługują mostów Matter**, a HADA jest takim mostem. Smart Life i tak doda komputer, ale każde urządzenie nazwie od produktu z własnego katalogu, na przykład *WD-6ES*, i **ani nie pokaże jego stanu, ani nie przekaże tego, co tam przełączysz**. Most nie może tego zmienić; twórcy matter.js, na którym zbudowany jest most HADA, [wymieniają to wśród znanych problemów](https://github.com/matter-js/matter.js/blob/main/docs/KNOWN_ISSUES.md#tuya). Usuń komputer ze Smart Life i dodaj go do innej aplikacji. Strona Matter oznacza Smart Life w części **Aplikacje, w których jest ten komputer**.

Wersja 1.15.3 pokazywała numer każdego urządzenia w Matter w nadziei, że Smart Life nazywa po nim urządzenia. Tak nie jest, więc numeru już nie ma.

## Co jest udostępniane { #what-is-shared }

Udostępnić można tylko to, co jest włączone na stronie **Encje**. Z tego **Co jest udostępniane** na stronie Matter wybiera według rodzaju: przełączniki i suwaki, sensory, przyciski, szybkie akcje. Żeby wyłączyć pojedynczą encję bez wyłączania całej grupy, odznacz ją w tabeli **Encja po encji** poniżej.

**Uśpienie, hibernacja, wyłączenie, ponowne uruchomienie i wylogowanie** mają tam osobny przełącznik, wyłączony, dopóki go nie włączysz, nawet jeśli są włączone dla Home Assistant: tego, co udostępnisz, może użyć każdy, kto ma tę aplikację w Twoim domu, także głosem.

**Głośność jako ściemniane gniazdko** jest dla Alexy, która nie pokazuje głośników tego rodzaju. Wyłączony głośnik jest wyciszony i zachowuje głośność; wyłączone ściemniane gniazdko ma najniższą wartość, a po włączeniu wraca do poprzedniej.

## Warto wiedzieć { #good-to-know }

- **Laptop uśpiony albo poza domem jest w aplikacji offline.** Nic na niego nie czeka.
- **Komputer ogłasza się tylko w jednej sieci**, tej, przez którą łączy się z internetem, a w VPN tylko wtedy, gdy go wybierzesz. W części **Zaawansowane** można wybrać inną.
- **Encje, których chwilowo nie ma**, na przykład te z aplikacji Tray, zanim ktoś się zaloguje, zostają w aplikacji jako offline, żeby nie zapomniała ich nazw i pokoi.
- **Usunięcie komputera** z aplikacji: w niej samej albo w HADA, w części **Aplikacje, w których jest ten komputer**. Aplikacja straci go razem ze wszystkim, co z nim ustawiono.
- **Zaczęcie od nowa:** **Resetuj Matter** w części **Aplikacje, w których jest ten komputer** usuwa wszystkie aplikacje, czyści zapisany stan Matter i tworzy nowe kody parowania.
- **Nie dodawaj go tą drogą do Home Assistant**, jeśli jest już z nim połączony: wszystko byłoby tam dwa razy, a do tego mniej. MQTT i integracja HADA przenoszą wszystko; patrz [Którą drogę połączenia wybrać](choosing.md).
- **Zajmuje miejsce:** program obsługujący Matter to około 85 MB na dysku i około 90 MB pamięci, a działa tylko wtedy, gdy Matter jest włączony.

## Gdy nie działa { #when-it-does-not-work }

| Co widać | Co zrobić |
|---|---|
| *Windows ma tę sieć oznaczoną jako publiczną* | Oznacz swoją sieć domową jako prywatną, jak opisano wyżej |
| *Portu Matter używa inny program* | Wybierz inny port w części **Zaawansowane**. Z innym niż 5540 Alexa może nie działać |
| Aplikacja nie znajduje komputera | Sprawdź, czy telefon, hub i komputer są w tej samej sieci, czy kod jest jeszcze widoczny i czy router nie oddziela od siebie urządzeń bezprzewodowych (*izolacja klientów*) ani nie blokuje multicastu (mDNS) |
| Google Home: nie można się połączyć albo urządzenie nie ma certyfikatu | Sprawdź projekt w Developer Console: numer producenta i produktu oraz czy należy do konta, którego używa aplikacja |
| Urządzenia są w aplikacji offline | Sprawdź na stronie Połączenia, czy Matter działa. Po zmianie sieci może to potrwać kilka minut |

Co się działo, widać na stronie **Logi**. O tym, co pilnuje, żeby Matter nie mógł więcej, niż powinien, mówi [Bezpieczeństwo](../reference/security.md#matter).
