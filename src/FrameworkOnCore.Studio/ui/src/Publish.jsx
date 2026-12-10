// ⑤ Publishing the converted application's image to Amazon ECR: built from the conversion's Dockerfile, pushed with the
// credentials of this machine's AWS CLI (Studio keeps none). Asked again every 2 s while it publishes.
import { useCallback, useEffect, useRef, useState } from 'react';
import Container from '@cloudscape-design/components/container';
import Header from '@cloudscape-design/components/header';
import SpaceBetween from '@cloudscape-design/components/space-between';
import ColumnLayout from '@cloudscape-design/components/column-layout';
import Button from '@cloudscape-design/components/button';
import FormField from '@cloudscape-design/components/form-field';
import Input from '@cloudscape-design/components/input';
import Alert from '@cloudscape-design/components/alert';
import Box from '@cloudscape-design/components/box';
import StatusIndicator from '@cloudscape-design/components/status-indicator';
import { api, post, remove } from './api.js';
import { t, duration } from './i18n.js';
import { LogSection } from './Parts.jsx';

const STATE_TYPE = { publishing: 'in-progress', done: 'success', failed: 'error', stopped: 'stopped' };

export default function Publish({ ctx }) {
  const [body, setBody] = useState(null);
  const [form, setForm] = useState(null);
  const timer = useRef(null);
  const load = useCallback(async () => {
    clearTimeout(timer.current);
    const b = await api(`/analyses/${ctx.id}/publish`);
    setBody(b);
    if (b.publish?.state === 'publishing') timer.current = setTimeout(() => load().catch(console.error), 2000);
    return b;
  }, [ctx.id]);
  useEffect(() => { load().catch(e => ctx.notify('error', e.message)); return () => clearTimeout(timer.current); }, [load, ctx.notify]);

  if (!body) return null;
  const { publish, defaults, log } = body;
  const k = publish?.state;
  const publishing = k === 'publishing';
  const built = ctx.conversion?.conversion?.state === 'done';
  // The values last given, else the defaults; what the user typed over them.
  const values = form ?? { region: publish?.region ?? defaults.region ?? '', repository: publish?.repository ?? defaults.repository ?? '', tag: publish?.tag ?? defaults.tag ?? '' };
  const set = key => ev => setForm({ ...values, [key]: ev.detail.value });
  const start = () => post(`/analyses/${ctx.id}/publish`, values).then(() => { setForm(null); return load(); }).catch(e => ctx.notify('error', e.message));
  const copy = () => navigator.clipboard.writeText(publish.image).then(() => ctx.notify('success', t('ecr.copied'))).catch(e => ctx.notify('error', e.message));

  return (
    <Container header={<Header variant="h2" description={t('ecr.description')}
      info={k && <StatusIndicator type={STATE_TYPE[k] ?? 'info'}>{t(`ecr.state.${k}`)}</StatusIndicator>}
      actions={publishing
        ? <Button onClick={() => remove(`/analyses/${ctx.id}/publish`).catch(e => ctx.notify('error', e.message)).then(load)}>{t('common.cancel')}</Button>
        : <Button variant="primary" disabled={!built} onClick={start}>{k === 'done' ? t('ecr.again') : t('ecr.publish')}</Button>}>
      {t('ecr.title')}</Header>}>
      <SpaceBetween size="m">
        {publishing && <StatusIndicator type="loading">{publish.step ?? t('ecr.state.publishing')} ・ {t('run.elapsed', duration(publish.started))}</StatusIndicator>}
        {k === 'done' && <Alert type="success" action={<Button iconName="copy" onClick={copy}>{t('ecr.copy')}</Button>}>
          {t('ecr.done')}<Box variant="code">{publish.image}</Box></Alert>}
        {k === 'failed' && <Alert type="error">{publish.error}</Alert>}
        {!built && <Alert type="info">{t('ecr.notBuilt')}</Alert>}
        {!publishing && <>
          <Box variant="p" color="text-body-secondary">{t('ecr.how')}</Box>
          <ColumnLayout columns={3}>
            <FormField label={t('ecr.region')} description={t('ecr.regionHint')}>
              <Input value={values.region} onChange={set('region')} placeholder="ap-northeast-1" />
            </FormField>
            <FormField label={t('ecr.repository')} description={t('ecr.repositoryHint')}>
              <Input value={values.repository} onChange={set('repository')} />
            </FormField>
            <FormField label={t('ecr.tag')} description={t('ecr.tagHint')}>
              <Input value={values.tag} onChange={set('tag')} placeholder="latest" />
            </FormField>
          </ColumnLayout>
        </>}
        <LogSection lines={log} open={publishing || k === 'failed'} />
      </SpaceBetween>
    </Container>
  );
}
