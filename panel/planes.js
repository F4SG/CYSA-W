import * as oidc from './oidc.js';
import {projectRequest, rememberDraft, rowCells, emptyRow, setStatus} from './project-api.js';
import {arduinoTargetId, initArduinoGuide, renderArduinoGuide, followArduinoPlan} from './arduino.js';

const $ = id => document.getElementById(id);
const operation = (path, options) => projectRequest('operacionBase', '/api/' + path, options);
const openSumo = (id, scenario) =>
    operation(`operacion/planes/${encodeURIComponent(id)}/sumo/${scenario}`, {method: 'POST'});
const requests = new Map();
const resolved = new Map();
let loading;
let loadingArduino;
let lastArduinoReport;
let trackedPlan;
let plansShown = [];
let renderedPlans = '';
let decision;
let sending = false;
let redirecting = false;
let trackingTimer;
let trackingRequest;
const modes = {webster: 'Webster', fijo: 'Plan fijo', emergencia: 'Emergencia simulada',
    manual: 'Manual (SUMO)', propuesta: 'Definida en panel'};
const operational = plan => ['webster', 'propuesta'].includes(plan.documento.modo);
const states = {validado: 'Validado', no_aprobado: 'No aprobado', autorizado: 'Autorizado',
    rechazado: 'Rechazado', vencido: 'Vencido'};
const evaluationLifetime = 15 * 60 * 1000;
const expiredMessage = 'La evaluación venció; repetir la simulación';
const unavailableMessage = 'Este plan ya no admite una decisión.';
const expired = (plan, now = Date.now()) => operational(plan) && plan.estado === 'validado'
    && now - Date.parse(plan.creado) > evaluationLifetime;

function drawPlans() {
    const now = Date.now();
    let available = false;
    const rows = plansShown.map(snapshot => {
        const plan = snapshot.estado === 'validado' ? resolved.get(snapshot.id) || snapshot : snapshot;
        const doc = plan.documento;
        const gain = plan.validacion.mejora_porcentaje;
        const evaluationExpired = expired(plan, now);
        const canDecide = operational(plan) && plan.estado === 'validado' && !evaluationExpired && !resolved.has(plan.id);
        available ||= canDecide;
        const name = doc.nombre || plan.origen?.caso;
        const row = rowCells([
            name ? name + ' · ' + doc.plan_id : doc.plan_id, modes[doc.modo] || 'Histórico', `${doc.verdes.NS} / ${doc.verdes.EO}`,
            Number.isFinite(gain) ? gain.toFixed(2) + ' %' : null,
            evaluationExpired ? 'Vencido' : states[plan.estado] || plan.estado,
            [plan.estado_envio || 'Sin envío', plan.detalle_envio].filter(Boolean).join(' · '),
        ]);
        const buttons = row.insertCell();
        buttons.className = 'module-actions';
        const operations = [['Ver seguimiento', () => openTracking(plan)], ['Evidencia', () => openEvidence(plan)]];
        if (canDecide && oidc.hasRole('operador')) {
            for (const [label, accion] of [['Autorizar', 'autorizar'], ['Rechazar', 'rechazar']]) {
                operations.push([label, () => openDecision({id: plan.id, label: doc.plan_id, accion}),
                    sending && decision?.id === plan.id]);
            }
        }
        for (const [label, click, disabled = false] of operations) {
            const button = document.createElement('button');
            button.textContent = label;
            button.disabled = disabled;
            button.onclick = click;
            buttons.append(button);
        }
        return row;
    });
    $('plansBody').replaceChildren(...(rows.length ? rows : [emptyRow(7, 'Todavía no hay propuestas evaluadas.')]));
    $('plansExamples').hidden = available;
}

export function loadPlans() {
    loading ??= refreshPlans().finally(() => { loading = null; });
    return loading;
}

export function loadArduino() {
    const render = board => {
        const plans = trackedPlan ? [...plansShown, trackedPlan] : plansShown;
        renderArduinoGuide(plans, board);
    };
    // Reevaluar la frescura mientras una consulta lenta sigue en curso.
    render(lastArduinoReport);
    loadingArduino ??= operation('banco/arduino').then(board => {
        lastArduinoReport = board;
        render(board);
    }, () => {
        lastArduinoReport = null;
        render(null);
    }).finally(() => { loadingArduino = null; });
    return loadingArduino;
}

async function refreshPlans() {
    const status = $('plansStatus');
    $('plansRefresh').disabled = true;
    try {
        const [plans, controller] = await Promise.all([operation('operacion/planes'), operation('operacion/estados')]);
        plansShown = plans.items;
        // Conservar los botones y el foco mientras solo cambian las fases del Arduino.
        const signature = JSON.stringify(plans.items.map(plan => [plan, expired(plan)]));
        if (signature !== renderedPlans) {
            drawPlans();
            renderedPlans = signature;
        }
        const targetId = arduinoTargetId();
        trackedPlan = targetId && !plans.items.some(plan => plan.id === targetId)
            ? await operation(`operacion/planes/${encodeURIComponent(targetId)}`) : null;
        const reports = controller.items.map(item => {
            const time = Date.parse(item.timestamp);
            const fresh = Number.isFinite(time) && Date.now() - time <= 30000;
            return rowCells([
                item.interseccion, item.fase_actual, item.plan_activo,
                fresh ? item.estado_controlador : 'Sin reporte reciente',
                Number.isFinite(time) ? new Date(time).toLocaleString('es') : '—',
            ]);
        });
        $('controllerBody').replaceChildren(...(reports.length ? reports : [emptyRow(5, 'El emulador aún no ha reportado su estado.')]));
        if (status.classList.contains('error')) setStatus(status);
    } catch (error) { setStatus(status, error.message, true); }
    finally { $('plansRefresh').disabled = false; }
}

function decisionIssue(id) {
    const snapshot = plansShown.find(plan => plan.id === id);
    if (snapshot && expired(snapshot)) return expiredMessage;
    if (resolved.has(id) || snapshot && snapshot.estado !== 'validado') return unavailableMessage;
    return '';
}

function openDecision(draft, restored = false) {
    if (sending || $('planDecision').open) return;
    const issue = decisionIssue(draft.id);
    if (issue) {
        drawPlans();
        setStatus($('plansStatus'), issue);
        return;
    }
    decision = draft;
    const title = draft.accion === 'autorizar' ? 'Autorizar plan' : 'Rechazar plan';
    $('planDecisionTitle').textContent = title;
    $('planDecisionSubmit').textContent = title;
    $('planDecisionName').textContent = draft.label;
    $('planReason').value = draft.motivo || '';
    setStatus($('planDecisionStatus'), restored ? 'Revisa el motivo y confirma tu decisión.' : '');
    $('planDecision').showModal();
}

function setSending(value) {
    sending = value;
    $('planDecisionSubmit').disabled = value;
    $('planDecisionCancel').disabled = value;
    $('planReason').readOnly = value;
    drawPlans();
}

export function restoreDecision(draft) {
    if (oidc.hasRole('operador')) openDecision(draft, true);
}

function showSimulationResult(plan) {
    const {referencia, candidato, motivos, aprobada, semilla, vehiculos} = plan.validacion;
    const format = new Intl.NumberFormat('es', {minimumFractionDigits: 2, maximumFractionDigits: 2});
    const labels = {total: 'Total', N: 'Norte', S: 'Sur', E: 'Este', W: 'Oeste'};
    const rows = Object.entries(labels).map(([key, label]) => {
        const before = referencia[key];
        const after = candidato[key];
        const change = before > 0 ? format.format(100 * (after - before) / before) + ' %'
            : (before === 0 && after === 0 ? '0 %' : null);
        return rowCells([label, Number.isFinite(before) ? format.format(before) : null,
            Number.isFinite(after) ? format.format(after) : null, change]);
    });
    const {plan_id, verdes} = plan.documento;
    $('planProposalVerdict').textContent = `${aprobada ? 'Validado en SUMO' : 'No aprobado'} · ${plan_id} · Verdes NS / EO ${verdes.NS} / ${verdes.EO} s · ${vehiculos} vehículos · semilla ${semilla}`;
    const reasons = $('planProposalReasons');
    reasons.replaceChildren(...motivos.map(reason => {
        const item = document.createElement('li');
        item.textContent = reason;
        return item;
    }));
    reasons.hidden = !motivos.length;
    $('planProposalMetrics').replaceChildren(...rows);
    $('planProposalResult').hidden = false;
}

function initPlanCreation() {
    const dialog = $('planProposal');
    const form = $('planProposalForm');
    const status = $('planProposalStatus');
    const submit = $('planProposalSubmit');
    const close = $('planProposalClose');
    const fields = [...form.querySelectorAll('input, select')];
    const sumoStatus = $('planProposalSumoStatus');
    const sumoButtons = [[$('planProposalSumoCandidate'), 'propuesta', 'la propuesta'],
        [$('planProposalSumoFixed'), 'fijo', 'el plan fijo']];
    let savedPlanId;
    let openingSumo = false;

    function updateSumoButtons() {
        for (const [button] of sumoButtons) button.disabled = !savedPlanId || submit.disabled || openingSumo;
    }

    for (const [button, scenario, label] of sumoButtons) {
        button.onclick = async () => {
            if (button.disabled) return;
            const id = savedPlanId;
            openingSumo = true;
            updateSumoButtons();
            setStatus(sumoStatus, `Abriendo ${label} en SUMO…`);
            try {
                await openSumo(id, scenario);
                if (savedPlanId === id && dialog.open)
                    setStatus(sumoStatus, 'Pulsa Reproducir en SUMO para iniciar la corrida.');
            } catch (error) {
                if (savedPlanId === id && dialog.open) setStatus(sumoStatus, error.message, true);
            } finally {
                openingSumo = false;
                updateSumoButtons();
            }
        };
    }
    $('planProposalOpen').onclick = () => {
        $('planProposalResult').hidden = true;
        savedPlanId = null;
        updateSumoButtons();
        setStatus(status);
        setStatus(sumoStatus);
        dialog.showModal();
    };
    close.onclick = () => dialog.close();
    dialog.addEventListener('cancel', event => { if (submit.disabled) event.preventDefault(); });
    form.onsubmit = async event => {
        event.preventDefault();
        if (submit.disabled) return;
        const body = Object.fromEntries(fields.map(field => [
            field.name, field.type === 'number' ? field.valueAsNumber : field.value.trim(),
        ]));
        submit.disabled = close.disabled = true;
        savedPlanId = null;
        updateSumoButtons();
        for (const field of fields) field.disabled = true;
        $('planProposalResult').hidden = true;
        setStatus(sumoStatus);
        setStatus(status, 'Simulando el plan fijo y el candidato…');
        try {
            const plan = await operation('operacion/planes', {method: 'POST', body, timeoutMs: 195000});
            showSimulationResult(plan);
            savedPlanId = plan.id;
            setStatus(status, 'Propuesta guardada. Ya puedes abrir las dos corridas en SUMO.');
            form.reset();
            await loading;
            await loadPlans();
        } catch (error) {
            setStatus(status, error.message, true);
        } finally {
            submit.disabled = close.disabled = false;
            updateSumoButtons();
            for (const field of fields) field.disabled = false;
        }
    };
}

const trackingNumber = new Intl.NumberFormat('es', {maximumFractionDigits: 2});
const trackingDate = new Intl.DateTimeFormat('es', {dateStyle: 'short', timeStyle: 'medium'});
const dispatchLabels = {pendiente: 'Pendiente de envío', enviado: 'Enviado · esperando recibo',
    aplicado: 'Aplicado · recibo confirmado', rechazado: 'Envío rechazado por el controlador', caducado: 'Envío caducado'};

function trackingFields(id, fields) {
    const rows = fields.map(([label, value]) => {
        const group = document.createElement('div');
        const term = document.createElement('dt');
        const description = document.createElement('dd');
        term.textContent = label;
        description.textContent = value ?? 'Sin dato registrado';
        group.append(term, description);
        return group;
    });
    $(id).replaceChildren(...rows);
}

function renderTracking(plan) {
    const validation = plan.validacion;
    const candidate = modes[plan.documento.modo] ?? 'Candidato';
    const baseline = plan.documento.modo === 'emergencia' ? 'Plan vigente' : 'Plan fijo';
    const number = (value, unit) => Number.isFinite(value) ? trackingNumber.format(value) + unit : null;
    const date = value => Number.isFinite(Date.parse(value)) ? trackingDate.format(new Date(value)) : null;
    $('trackingVerdict').textContent = validation.aprobada === true ? 'Validado en SUMO'
        : validation.aprobada === false ? 'No aprobado por SUMO' : 'Validación sin resultado registrado';
    trackingFields('trackingSimulation', [
        [baseline, number(validation.referencia?.total, ' s/vehículo')],
        [candidate, number(validation.candidato?.total, ' s/vehículo')],
        ['Mejora global', number(validation.mejora_porcentaje, ' %')],
        ['Demanda completada', number(validation.vehiculos, ' vehículos')],
        ['Duración del escenario', number(validation.duracion_s, ' s')],
        ['Semilla', validation.semilla],
    ]);
    const reasons = validation.motivos ?? [];
    $('trackingReasons').replaceChildren(...reasons.map(reason => {
        const item = document.createElement('li');
        item.textContent = reason;
        return item;
    }));
    $('trackingReasons').hidden = !reasons.length;

    const decisions = {autorizar: 'Autorizado por el operador', rechazar: 'Rechazado por el operador'};
    $('trackingDecisionStatus').textContent = decisions[plan.accion]
        || (expired(plan) ? 'Plazo de decisión vencido' : 'Sin decisión registrada');
    trackingFields('trackingDecision', plan.accion ? [
        ['Usuario', plan.usuario], ['Fecha y hora', date(plan.decision_creada)], ['Motivo', plan.motivo],
    ] : []);

    const status = plan.estado_envio;
    const dispatch = dispatchLabels[status] ?? (status || 'Sin envío al controlador');
    const statusElement = $('trackingDispatchStatus');
    if (statusElement.textContent !== dispatch) statusElement.textContent = dispatch;
    trackingFields('trackingDispatch', plan.envio_solicitud_id ? [
        ['ID del plan', plan.documento.plan_id],
        ['ID de la solicitud', plan.envio_solicitud_id],
        [status === 'aplicado' ? 'Fecha y hora del recibo' : 'Última actualización', date(plan.envio_actualizado)],
        ...(plan.detalle_envio ? [['Detalle', plan.detalle_envio]] : []),
    ] : []);
}

function openTracking(plan) {
    const dialog = $('planTracking');
    const status = $('planTrackingStatus');
    const request = Symbol();
    const sumoStatus = $('trackingSumoStatus');
    const buttons = [[$('trackingSumoCandidate'), 'propuesta'], [$('trackingSumoFixed'), 'fijo']];
    let available;
    let opening = false;
    const isCurrent = () => trackingRequest === request && dialog.open;
    const updateButtons = () => {
        for (const [button] of buttons) button.disabled = !available || opening;
    };
    trackingRequest = request;
    clearTimeout(trackingTimer);
    $('planTrackingId').textContent = plan.documento.plan_id;
    $('planTrackingContent').hidden = true;
    setStatus(status, 'Cargando seguimiento…');
    setStatus(sumoStatus);
    updateButtons();
    for (const [button, scenario] of buttons) {
        button.onclick = async () => {
            if (button.disabled || !isCurrent()) return;
            opening = true;
            updateButtons();
            setStatus(sumoStatus, 'Abriendo SUMO…');
            try {
                await openSumo(plan.id, scenario);
                if (isCurrent()) setStatus(sumoStatus, 'Pulsa Reproducir en SUMO para iniciar la corrida.');
            } catch (error) {
                if (isCurrent()) setStatus(sumoStatus, error.message, true);
            } finally {
                opening = false;
                if (isCurrent()) updateButtons();
            }
        };
    }
    dialog.showModal();

    async function refresh() {
        try {
            const latest = await operation(`operacion/planes/${encodeURIComponent(plan.id)}`);
            if (!isCurrent()) return;
            renderTracking(latest);
            const hasReplay = latest.sumo_reproduccion_disponible === true;
            if (available !== hasReplay && !opening) setStatus(sumoStatus, hasReplay ? ''
                : 'Esta evaluación no tiene corridas guardadas para abrir en SUMO.');
            available = hasReplay;
            updateButtons();
            $('planTrackingContent').hidden = false;
            setStatus(status);
            if (['pendiente', 'enviado'].includes(latest.estado_envio)) trackingTimer = setTimeout(refresh, 2000);
        } catch (error) {
            if (trackingRequest === request && dialog.open) setStatus(status, error.message, true);
        }
    }

    refresh();
}

async function openEvidence(plan) {
    $('planEvidenceTitle').textContent = plan.documento.plan_id;
    $('planEvidenceData').textContent = '';
    setStatus($('planEvidenceStatus'), 'Cargando evidencia…');
    const dialog = $('planEvidence');
    dialog.showModal();
    try {
        const auditoria = await operation(`operacion/planes/${plan.id}/auditoria`);
        if ($('planEvidenceTitle').textContent !== plan.documento.plan_id) return;
        $('planEvidenceData').textContent = JSON.stringify({
            plan: plan.documento, validacion: plan.validacion, origen: plan.origen, auditoria,
        }, null, 2);
        setStatus($('planEvidenceStatus'));
    } catch (error) { setStatus($('planEvidenceStatus'), error.message, true); }
}

export function initPlans() {
    initArduinoGuide();
    initPlanCreation();
    $('plansRefresh').onclick = () => Promise.all([loadPlans(), loadArduino()]);
    const dialog = $('planDecision');
    $('planDecisionCancel').onclick = () => { if (!sending) dialog.close(); };
    dialog.addEventListener('cancel', event => { if (sending) event.preventDefault(); });
    window.addEventListener('pageshow', event => {
        if (!event.persisted || !redirecting) return;
        redirecting = false;
        setSending(false);
        setStatus($('planDecisionStatus'));
    });
    $('planEvidenceClose').onclick = () => $('planEvidence').close();
    $('planTrackingClose').onclick = () => $('planTracking').close();
    $('planTracking').addEventListener('close', () => {
        trackingRequest = null;
        clearTimeout(trackingTimer);
    });
    $('planDecisionForm').onsubmit = async event => {
        event.preventDefault();
        if (sending || !dialog.open || !decision) return;
        const issue = decisionIssue(decision.id);
        if (issue) {
            dialog.close();
            drawPlans();
            setStatus($('plansStatus'), issue);
            return;
        }
        const motivo = $('planReason').value.trim();
        const status = $('planDecisionStatus');
        if (motivo.length < 5) { setStatus(status, 'Escribe un motivo de al menos cinco caracteres.', true); return; }
        const {id, accion} = decision;
        const key = JSON.stringify([id, accion, motivo]);
        setSending(true);
        setStatus(status, 'Registrando decisión…');
        try {
            if (!oidc.mfaReady()) {
                rememberDraft('planes', {...decision, motivo});
                setStatus(status, 'Abriendo verificación de dos pasos…');
                await oidc.login({mfa: true});
                redirecting = true;
                return;
            }
            if (!requests.has(key)) requests.set(key, crypto.randomUUID());
            const saved = await operation(`operacion/planes/${id}/decisiones`, {
                method: 'POST', body: {solicitud_id: requests.get(key), accion, motivo},
            });
            resolved.set(id, saved);
            if (accion === 'autorizar') {
                const plan = plansShown.find(row => row.id === id);
                if (plan) followArduinoPlan(plan);
            }
            requests.delete(key);
            dialog.close();
            setStatus($('plansStatus'), 'Decisión registrada.');
        } catch (error) {
            if (error.status === 409 || error.status === 404) {
                const plan = plansShown.find(row => row.id === id);
                resolved.set(id, plan && error.message === expiredMessage ? {...plan, estado: 'vencido'} : null);
                requests.delete(key);
                dialog.close();
                setStatus($('plansStatus'), error.message || unavailableMessage);
            } else {
                setStatus(status, error.message, true);
            }
        } finally {
            if (!redirecting) setSending(false);
        }
        if (resolved.has(id)) {
            await loading;
            await loadPlans();
        }
    };
}
