/*
  Lumen ARGB Controller — прошивка
  ---------------------------------
  Платы:   Arduino Nano / Uno / Pro Mini (ATmega328P), ESP32 DevKit (с USB-UART чипом).
  Библиотека: FastLED (Arduino IDE → Library Manager → "FastLED").

  Подключение к ARGB-хабу (3-pin 5V, вход "M/B" / "SYNC" / "IN"):
    DATA_PIN ──[резистор 330 Ом]──> D (DIN, средний контакт)
    GND      ─────────────────────> GND
    +5V хаба к плате НЕ подключать, если плата питается от USB.

  Эффекты считаются на самой плате — ПК отправляет только команды,
  поэтому приложение почти не грузит компьютер, а подсветка продолжает
  работать (и помнит настройки), даже когда Lumen закрыт.

  Протокол (115200 8N1):
    кадр  = A5 5A CMD LEN PAYLOAD[LEN] CRC8   (CRC8 poly 0x07 по CMD, LEN, PAYLOAD)
    ответ = тот же формат, CMD | 0x80
    перед кадром ПК шлёт байт пробуждения 0xFF и ждёт ~25 мс:
    плата перестаёт обновлять ленту, пока принимает команду, и ни один байт не теряется.
*/

#include <FastLED.h>
#include <EEPROM.h>

// ───────────── Настройки железа ─────────────
#if defined(ESP32)
  #define DATA_PIN   16
  #define MAX_LEDS   600
  #define BOARD_ID   2
#else
  #define DATA_PIN   6
  #define MAX_LEDS   300
  #define BOARD_ID   1
#endif

#define LED_TYPE     WS2812B
#define COLOR_ORDER  GRB
#define BAUD         115200
#define FW_VERSION   1
#define FRAME_MS     16          // ~60 кадров/с
// Даже в статике (и когда подсветка выключена) кадр повторяется 20 раз в секунду:
// хабы с пультом считают вход M/B «живым», только пока по нему идёт сигнал,
// иначе возвращаются к своим эффектам.
#define KEEPALIVE_MS 50

// ───────────── Протокол ─────────────
#define SYNC1        0xA5
#define SYNC2        0x5A
#define CMD_HELLO    0x01
#define CMD_SET      0x02
#define CMD_SAVE     0x03
#define RESP_FLAG    0x80
#define MAX_PAYLOAD  32
#define STATE_LEN    12
#define LISTEN_MS    40

enum Mode : uint8_t {
  M_STATIC = 0, M_BREATHE, M_SPECTRUM, M_RAINBOW,
  M_GRADIENT, M_COMET, M_TWINKLE, M_AURORA, M_COUNT
};

// Упакованное состояние (тот же формат, что приходит по USB и лежит в EEPROM):
// [0] power [1] mode [2] brightness [3] speed [4..6] color1 RGB [7..9] color2 RGB [10..11] led count LE
struct State {
  uint8_t  power;
  uint8_t  mode;
  uint8_t  brightness;
  uint8_t  speed;
  CRGB     c1;
  CRGB     c2;
  uint16_t count;
};

CRGB     leds[MAX_LEDS];
State    target;
CRGB     curC1, curC2;           // плавно догоняют target.c1 / c2
uint8_t  level = 0;              // текущая яркость вывода (0 — выключено)
uint16_t activeCount = MAX_LEDS;
uint32_t phase = 0;
uint16_t cometLast = 0;
uint32_t lastFrame = 0;
uint32_t lastShow = 0;
bool     needShow = true;

// ───────────── CRC ─────────────
static uint8_t crc8(uint8_t crc, uint8_t data) {
  crc ^= data;
  for (uint8_t i = 0; i < 8; i++)
    crc = (crc & 0x80) ? (uint8_t)((crc << 1) ^ 0x07) : (uint8_t)(crc << 1);
  return crc;
}

// ───────────── Состояние ─────────────
static void packState(const State &s, uint8_t *b) {
  b[0] = s.power; b[1] = s.mode; b[2] = s.brightness; b[3] = s.speed;
  b[4] = s.c1.r; b[5] = s.c1.g; b[6] = s.c1.b;
  b[7] = s.c2.r; b[8] = s.c2.g; b[9] = s.c2.b;
  b[10] = (uint8_t)(s.count & 0xFF); b[11] = (uint8_t)(s.count >> 8);
}

static void setCount(uint16_t n) {
  if (n == activeCount) return;
  if (n < activeCount) {
    // Гасим «хвост», пока контроллер ещё знает старую длину.
    fill_solid(leds + n, activeCount - n, CRGB::Black);
    FastLED.show();
  }
  activeCount = n;
  cometLast = 0;
  FastLED[0].setLeds(leds, n);
  needShow = true;
}

static void applyState(const uint8_t *b) {
  uint8_t mode = b[1] < (uint8_t)M_COUNT ? b[1] : (uint8_t)M_STATIC;
  if (mode != target.mode) {
    fill_solid(leds, activeCount, CRGB::Black);
    cometLast = 0;
  }
  target.power      = b[0] ? 1 : 0;
  target.mode       = mode;
  target.brightness = b[2];
  target.speed      = b[3];
  target.c1         = CRGB(b[4], b[5], b[6]);
  target.c2         = CRGB(b[7], b[8], b[9]);
  uint16_t n = (uint16_t)b[10] | ((uint16_t)b[11] << 8);
  if (n < 1) n = 1;
  if (n > MAX_LEDS) n = MAX_LEDS;
  target.count = n;
  setCount(n);
  needShow = true;
}

// EEPROM: 'L' 'M' версия | 12 байт состояния | CRC8
#define EE_SIZE (3 + STATE_LEN + 1)

// Пишем только изменившиеся байты — EEPROM не изнашивается (работает и на AVR, и на ESP32).
static void eeWrite(int addr, uint8_t v) {
  if (EEPROM.read(addr) != v) EEPROM.write(addr, v);
}

static void saveState() {
  uint8_t b[STATE_LEN];
  packState(target, b);
  uint8_t c = 0;
  for (uint8_t i = 0; i < STATE_LEN; i++) c = crc8(c, b[i]);
  eeWrite(0, 'L'); eeWrite(1, 'M'); eeWrite(2, 1);
  for (uint8_t i = 0; i < STATE_LEN; i++) eeWrite(3 + i, b[i]);
  eeWrite(3 + STATE_LEN, c);
#if defined(ESP32)
  EEPROM.commit();
#endif
}

static bool loadState() {
  if (EEPROM.read(0) != 'L' || EEPROM.read(1) != 'M' || EEPROM.read(2) != 1) return false;
  uint8_t b[STATE_LEN], c = 0;
  for (uint8_t i = 0; i < STATE_LEN; i++) { b[i] = EEPROM.read(3 + i); c = crc8(c, b[i]); }
  if (c != EEPROM.read(3 + STATE_LEN)) return false;
  applyState(b);
  return true;
}

static void loadDefaults() {
  const uint8_t b[STATE_LEN] = { 1, M_RAINBOW, 160, 90, 0, 140, 255, 255, 0, 170, 40, 0 };
  applyState(b);
}

// ───────────── Отправка ─────────────
static void sendFrame(uint8_t cmd, const uint8_t *p, uint8_t len) {
  uint8_t c = crc8(crc8(0, cmd), len);
  Serial.write(SYNC1); Serial.write(SYNC2); Serial.write(cmd); Serial.write(len);
  for (uint8_t i = 0; i < len; i++) { Serial.write(p[i]); c = crc8(c, p[i]); }
  Serial.write(c);
}

static void sendStatus(uint8_t cmd, uint8_t code) {
  sendFrame(cmd | RESP_FLAG, &code, 1);
}

// ───────────── Приём ─────────────
enum ParseState : uint8_t { PS_SYNC1, PS_SYNC2, PS_CMD, PS_LEN, PS_PAYLOAD, PS_CRC };
ParseState ps = PS_SYNC1;
uint8_t rxCmd, rxLen, rxPos, rxBuf[MAX_PAYLOAD];

static void handleFrame() {
  switch (rxCmd) {
    case CMD_HELLO: {
      const uint8_t p[7] = { 'L', 'U', 'M', FW_VERSION,
                             (uint8_t)(MAX_LEDS & 0xFF), (uint8_t)(MAX_LEDS >> 8), BOARD_ID };
      sendFrame(CMD_HELLO | RESP_FLAG, p, sizeof(p));
      break;
    }
    case CMD_SET:
      if (rxLen < STATE_LEN) { sendStatus(CMD_SET, 1); break; }
      applyState(rxBuf);
      sendStatus(CMD_SET, 0);
      break;
    case CMD_SAVE:
      saveState();
      sendStatus(CMD_SAVE, 0);
      break;
    default:
      sendStatus(rxCmd, 2);
      break;
  }
}

// Возвращает true, когда принят и обработан целый корректный кадр.
static bool feed(uint8_t b) {
  switch (ps) {
    case PS_SYNC1:
      if (b == SYNC1) ps = PS_SYNC2;
      break;
    case PS_SYNC2:
      ps = (b == SYNC2) ? PS_CMD : (b == SYNC1 ? PS_SYNC2 : PS_SYNC1);
      break;
    case PS_CMD:
      rxCmd = b; ps = PS_LEN;
      break;
    case PS_LEN:
      if (b > MAX_PAYLOAD) { ps = PS_SYNC1; break; }
      rxLen = b; rxPos = 0;
      ps = b ? PS_PAYLOAD : PS_CRC;
      break;
    case PS_PAYLOAD:
      rxBuf[rxPos++] = b;
      if (rxPos >= rxLen) ps = PS_CRC;
      break;
    case PS_CRC: {
      ps = PS_SYNC1;
      uint8_t c = crc8(crc8(0, rxCmd), rxLen);
      for (uint8_t i = 0; i < rxLen; i++) c = crc8(c, rxBuf[i]);
      if (c != b) return false;
      handleFrame();
      return true;
    }
  }
  return false;
}

// Пока идёт приём, лента не обновляется (FastLED.show() на AVR отключает
// прерывания и съел бы байты UART). Выходим сразу после целого кадра
// или после LISTEN_MS тишины.
static void pollSerial() {
  if (!Serial.available()) return;
  uint32_t last = millis();
  for (;;) {
    while (Serial.available()) {
      last = millis();
      if (feed((uint8_t)Serial.read()) && !Serial.available()) return;
    }
    if (millis() - last > LISTEN_MS) { ps = PS_SYNC1; return; }
  }
}

// ───────────── Плавность ─────────────
static bool approach(uint8_t &cur, uint8_t tgt, uint8_t rate) {
  if (cur == tgt) return false;
  int16_t d = (int16_t)tgt - (int16_t)cur;
  int16_t s = (int16_t)(((int32_t)d * rate) / 256);
  if (s == 0) s = d > 0 ? 1 : -1;
  cur = (uint8_t)((int16_t)cur + s);
  return true;
}

static bool approachColor(CRGB &cur, const CRGB &tgt, uint8_t rate) {
  bool a = approach(cur.r, tgt.r, rate);
  bool b = approach(cur.g, tgt.g, rate);
  bool c = approach(cur.b, tgt.b, rate);
  return a || b || c;
}

static bool isAnimated(uint8_t mode) { return mode != M_STATIC; }

// ───────────── Эффекты ─────────────
static void renderFrame() {
  const uint16_t n = activeCount;
  phase += 16u + (uint32_t)target.speed * 3u;
  const uint16_t p  = (uint16_t)phase;
  const uint8_t  p8 = (uint8_t)(p >> 8);

  switch (target.mode) {
    case M_STATIC:
      fill_solid(leds, n, curC1);
      break;

    case M_BREATHE: {
      uint8_t b = ease8InOutQuad(triwave8((uint8_t)(phase >> 7)));
      b = scale8(b, 240) + 15;
      CRGB c = curC1; c.nscale8_video(b);
      fill_solid(leds, n, c);
      break;
    }

    case M_SPECTRUM:
      fill_solid(leds, n, CHSV(p8, 255, 255));
      break;

    case M_RAINBOW:
      fill_rainbow(leds, n, p8, n > 1 ? (uint8_t)(256 / n) : 0);
      break;

    case M_GRADIENT:
      for (uint16_t i = 0; i < n; i++) {
        uint8_t pos = (uint8_t)(((uint32_t)i * 256u) / n) + p8;
        leds[i] = blend(curC1, curC2, triwave8(pos));
      }
      break;

    case M_COMET: {
      fadeToBlackBy(leds, n, 48);
      uint16_t head = (uint16_t)(((uint32_t)p * n) >> 16);
      uint16_t i = cometLast;
      while (i != head) { i = (uint16_t)((i + 1) % n); leds[i] = curC1; }
      leds[head] = curC1;
      cometLast = head;
      break;
    }

    case M_TWINKLE: {
      CRGB bg = curC2; bg.nscale8_video(40);
      for (uint16_t i = 0; i < n; i++) nblend(leds[i], bg, 10);
      uint8_t chance = 8 + target.speed / 3;
      uint8_t tries = (uint8_t)(n / 16 + 1);
      for (uint8_t k = 0; k < tries; k++)
        if (random8() < chance) leds[random16(n)] = curC1;
      break;
    }

    case M_AURORA: {
      uint16_t t = (uint16_t)(phase >> 5);
      for (uint16_t i = 0; i < n; i++) {
        uint8_t nz = inoise8((uint16_t)(i * 56u), t);
        int16_t v = ((int16_t)nz - 128) * 2 + 128;
        uint8_t m = (uint8_t)constrain(v, 0, 255);
        CRGB c = blend(curC1, curC2, m);
        c.nscale8_video((uint8_t)(150 + (nz >> 1) - 32));
        leds[i] = c;
      }
      break;
    }

    default:
      fill_solid(leds, n, curC1);
      break;
  }
}

// ───────────── Arduino ─────────────
void setup() {
  Serial.begin(BAUD);
#if defined(ESP32)
  EEPROM.begin(EE_SIZE);
#endif
  FastLED.addLeds<LED_TYPE, DATA_PIN, COLOR_ORDER>(leds, MAX_LEDS).setCorrection(TypicalLEDStrip);
  FastLED.setDither(DISABLE_DITHER);
  FastLED.setBrightness(0);
  FastLED.clear(true);                 // гасим всё, что могло остаться после подачи питания
  activeCount = MAX_LEDS;
  target.mode = M_STATIC;

  if (!loadState()) loadDefaults();
  curC1 = target.c1;                   // цвета сразу верные, плавно нарастает только яркость
  curC2 = target.c2;
  level = 0;
  random16_add_entropy((uint16_t)micros());
}

void loop() {
  pollSerial();

  uint32_t now = millis();
  if (now - lastFrame < FRAME_MS) return;
  lastFrame = now;

  uint8_t targetLevel = target.power ? target.brightness : 0;
  bool changing = approach(level, targetLevel, 32);
  changing |= approachColor(curC1, target.c1, 40);
  changing |= approachColor(curC2, target.c2, 40);

  bool animated = isAnimated(target.mode) && level > 0;
  bool keepAlive = now - lastShow >= KEEPALIVE_MS;
  if (!animated && !changing && !needShow && !keepAlive) return;

  // Статика без изменений: просто повторяем последний кадр, эффект не пересчитываем.
  if (animated || changing || needShow) renderFrame();
  FastLED.setBrightness(level);
  FastLED.show();
  lastShow = now;
  needShow = false;
}
