(function () {
    "use strict";

    function initConvert() {
        var form = document.querySelector("[data-convert-form]");
        if (!form) {
            return;
        }

        var target = form.querySelector("[data-convert-target]");
        var submit = form.querySelector("[data-convert-submit]");
        var errorBox = form.querySelector("[data-convert-error]");

        function showError(message) {
            if (!errorBox) {
                errorBox = document.createElement("div");
                errorBox.className = "cc-alert cc-alert-error";
                errorBox.setAttribute("role", "alert");
                form.insertBefore(errorBox, form.firstChild);
            }

            errorBox.textContent = message || "";
            errorBox.hidden = !message;
        }

        if (!target || !submit) {
            return;
        }

        target.addEventListener("change", function () {
            showError("");
            submit.disabled = !target.value;
        });

        form.addEventListener("submit", function (event) {
            showError("");

            if (!target.value) {
                event.preventDefault();
                showError("Choose an output format before starting the conversion.");
                target.focus();
                return;
            }

            submit.disabled = true;
            submit.textContent = "Starting conversion...";
        });

        submit.disabled = !target.value;
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", initConvert);
    } else {
        initConvert();
    }
})();