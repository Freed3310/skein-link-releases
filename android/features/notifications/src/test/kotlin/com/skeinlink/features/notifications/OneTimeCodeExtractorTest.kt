package com.skeinlink.features.notifications

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class OneTimeCodeExtractorTest {
    @Test
    fun `extracts notification codes next to Russian and English verification markers`() {
        assertEquals("123456", OneTimeCodeExtractor.extractNotification("Вход", "Ваш код подтверждения: 123 456"))
        assertEquals("A7B9C2", OneTimeCodeExtractor.extractNotification("Account", "Verification code is A7B9-C2"))
        assertEquals("4831", OneTimeCodeExtractor.extractNotification("", "4831 — одноразовый код для входа"))
        assertEquals("5276", OneTimeCodeExtractor.extractNotification("Коды подтверждения", "Код: 5276"))
        assertEquals("246810", OneTimeCodeExtractor.extractNotification("Confirm sign-in", "Your codes: 246810"))
    }

    @Test
    fun `accepts a bare token only in SMS`() {
        assertEquals("908172", OneTimeCodeExtractor.extract("908172"))
        assertNull(OneTimeCodeExtractor.extractNotification("", "908172"))
        assertNull(OneTimeCodeExtractor.extractNotification("908172", ""))
    }

    @Test
    fun `rejects unrelated numbers and words`() {
        assertNull(OneTimeCodeExtractor.extract("Позвоните +7 999 123-45-67"))
        assertNull(OneTimeCodeExtractor.extract("Встреча 15.09.2026 в 18:30"))
        assertNull(OneTimeCodeExtractor.extract("Декодирование завершено: 123456 байт"))
        assertNull(OneTimeCodeExtractor.extract("security notice without digits"))
    }

    @Test
    fun `chooses the token nearest to the verification marker`() {
        assertEquals("246810", OneTimeCodeExtractor.extractNotification("Уведомление", "Сессия 76543210. Код: 246810"))
    }

    @Test
    fun `rejects promotional and ordinary non-verification codes`() {
        assertNull(OneTimeCodeExtractor.extractNotification("Скидка", "Ваш промокод: SALE20"))
        assertNull(OneTimeCodeExtractor.extractNotification("Offer", "Your promo code: 123456"))
        assertNull(OneTimeCodeExtractor.extractNotification("Магазин", "Код купона 246810"))
        assertNull(OneTimeCodeExtractor.extractNotification("Заказ", "Код заказа: 5276"))
        assertNull(OneTimeCodeExtractor.extractNotification("Заказ", "Код: 5276"))
        assertNull(OneTimeCodeExtractor.extractNotification("Store", "Order code: 5276"))
        assertNull(OneTimeCodeExtractor.extractNotification("Сервис", "Код ошибки: 5276"))
        assertNull(OneTimeCodeExtractor.extractNotification("Service", "Error code: 5276"))
        assertNull(OneTimeCodeExtractor.extract("Ваш код скидки: 123456"))
        assertEquals("5276", OneTimeCodeExtractor.extractNotification("Заказ", "Код подтверждения: 5276"))
    }

    @Test
    fun `does not match code inside another word or distant from token`() {
        assertNull(OneTimeCodeExtractor.extractNotification("Промокоды", "246810"))
        assertNull(OneTimeCodeExtractor.extractNotification("Кодирование", "246810"))
        assertNull(
            OneTimeCodeExtractor.extractNotification(
                "Код подтверждения",
                "Здесь очень длинный поясняющий текст про другую тему, несколько отдельных " +
                    "предложений и посторонний номер 246810",
            ),
        )
    }

    @Test
    fun `ignores Jira issue keys near a code marker and in markdown links`() {
        val jira =
            "Test User **mentioned** you in a new comment on bug " +
                "[ABC-1234: Уведомления. Нет текста в сообщении]" +
                "(https://jira.example.org/browse/ABC-1234):"
        assertNull(OneTimeCodeExtractor.extractNotification("Jira", jira))
        assertNull(OneTimeCodeExtractor.extractNotification("Код:", "ABC-1234"))
        assertNull(OneTimeCodeExtractor.extractNotification("Verification code", "https://example.org/123456"))
    }

    @Test
    fun `ignores device diagnostics and nearby unrelated fields`() {
        val diagnostics =
            "Версия приложения: 1.2.7\nАндроид: 13 (SDK 33)\n" +
                "Устройство: TECNO / TECNO / TECNO CI6n\nКод устройства: TECNO-CI6n\n" +
                "Продукт: CI6n-RU\nПорт: 1443"
        assertNull(OneTimeCodeExtractor.extractNotification("Диагностика", diagnostics))
        assertNull(OneTimeCodeExtractor.extractNotification("Код", "Устройство: CI6n"))
    }
}
